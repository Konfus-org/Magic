using System.Linq;
using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material set of a renderer in a file: an array with one item for each slot.
/// </summary>
public sealed class MaterialSetJsonConverterTests
{
    private readonly MaterialSets _sets = new();

    private readonly JsonDialect _json;

    public MaterialSetJsonConverterTests() => _json = Json.Dialect.With(new MaterialSetJsonConverter(_sets));

    [Fact]
    public void ASetIsReadAsItWasWritten()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(40) };
        stone.Overrides["tint"] = new MaterialParam { X = 2 };
        MaterialSet set = _sets.Add(stone, new MaterialInstance { Handle = new AssetHandle<Material>(41) });
        JsonElement written = _json.Write(set, typeof(MaterialSet)).Value;

        Result<object> read = _json.Read(written, typeof(MaterialSet));

        Assert.Equal(set, read.Value);
    }

    [Fact]
    public void ASlotThatSetsNoParamIsWrittenAsItsHandleAlone()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(42) };
        JsonElement handle = _json.Write(stone.Handle, typeof(AssetHandle<Material>)).Value;

        JsonElement written = _json.Write(_sets.Add(stone), typeof(MaterialSet)).Value;

        Assert.Equal(handle.GetRawText(), written[0].GetRawText());
    }

    [Fact]
    public void ASlotThatSetsAParamIsWrittenWithItsOverrides()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(43) };
        stone.Overrides["tint"] = new MaterialParam { X = 2 };

        JsonElement written = _json.Write(_sets.Add(stone), typeof(MaterialSet)).Value;

        Assert.True(written[0].GetProperty("overrides").TryGetProperty("tint", out _));
    }

    [Fact]
    public void AReadFailsForMoreSlotsThanTheCapacity()
    {
        JsonElement handle = _json.Write(new AssetHandle<Material>(44), typeof(AssetHandle<Material>)).Value;
        string slots = string.Join(',', Enumerable.Repeat(handle.GetRawText(), MaterialSet.Capacity + 1));

        Result<object> read = _json.Read(JsonElement.Parse($"[{slots}]"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadFailsForAValueThatIsNotAnArray()
    {
        Result<object> read = _json.Read(JsonElement.Parse("5"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadWithNoRunFails()
    {
        Result<object> read = Json.Read(JsonElement.Parse("[]"), typeof(MaterialSet));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AWriteWithNoRunFails()
    {
        Result<JsonElement> written = Json.Write(new Renderer(), typeof(Renderer));

        Assert.False(written.Ok);
    }
}
