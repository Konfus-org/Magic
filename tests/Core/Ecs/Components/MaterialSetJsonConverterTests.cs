using System.Linq;
using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material set of a renderer in a file: an array with one item for each slot.
/// </summary>
public sealed class MaterialSetJsonConverterTests
{
    [Fact]
    public void ASetIsReadAsItWasWritten()
    {
        (MaterialSets sets, JsonDialect json) = CreateDialect();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(40) };
        stone.Overrides["tint"] = new MaterialParam { X = 2 };
        MaterialSet set = sets.Add(stone, new MaterialInstance { Handle = new AssetHandle<Material>(41) });
        JsonElement written = json.Write(set, typeof(MaterialSet)).Value;

        Result<object> read = json.Read(written, typeof(MaterialSet));

        Assert.Equal(set, read.Value);
    }

    [Fact]
    public void ASlotThatSetsNoParamIsWrittenAsItsHandleAlone()
    {
        (MaterialSets sets, JsonDialect json) = CreateDialect();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(42) };
        JsonElement handle = json.Write(stone.Handle, typeof(AssetHandle<Material>)).Value;

        JsonElement written = json.Write(sets.Add(stone), typeof(MaterialSet)).Value;

        Assert.Equal(handle.GetRawText(), written[0].GetRawText());
    }

    [Fact]
    public void ASlotThatSetsAParamIsWrittenWithItsOverrides()
    {
        (MaterialSets sets, JsonDialect json) = CreateDialect();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(43) };
        stone.Overrides["tint"] = new MaterialParam { X = 2 };

        JsonElement written = json.Write(sets.Add(stone), typeof(MaterialSet)).Value;

        Assert.True(written[0].GetProperty("overrides").TryGetProperty("tint", out _));
    }

    [Fact]
    public void AReadFailsForMoreSlotsThanTheCapacity()
    {
        (_, JsonDialect json) = CreateDialect();
        JsonElement handle = json.Write(new AssetHandle<Material>(44), typeof(AssetHandle<Material>)).Value;
        string slots = string.Join(',', Enumerable.Repeat(handle.GetRawText(), MaterialSet.Capacity + 1));

        Result<object> read = json.Read(JsonElement.Parse($"[{slots}]"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadFailsForAValueThatIsNotAnArray()
    {
        (_, JsonDialect json) = CreateDialect();

        Result<object> read = json.Read(JsonElement.Parse("5"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadWithNoRunFails()
    {
        JsonDialect json = JsonDialect.CreateCore();

        Result<object> read = json.Read(JsonElement.Parse("[]"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AWriteWithNoRunFails()
    {
        JsonDialect json = JsonDialect.CreateCore();

        Result<JsonElement> written = json.Write(new Renderer(), typeof(Renderer));

        Assert.False(written.Ok);
    }

    // A new store, and the dialect that reads and writes its sets.
    private static (MaterialSets Sets, JsonDialect Json) CreateDialect()
    {
        MaterialSets sets = new(new FakeTime());

        return (
            sets,
            new JsonDialect(Registration.Core.Given.Contexts, new HandleRecords(), new MaterialSetJsonConverter(sets))
        );
    }
}
