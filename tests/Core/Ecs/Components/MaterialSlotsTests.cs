using System.Text;
using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The slots of materials in a file: a handle each, or a handle with its overrides.
/// </summary>
public sealed class MaterialSlotsTests
{
    [Theory]
    [InlineData("""{"effects":[{"id":5}]}""")]
    [InlineData("""{"effects":[{},{"id":5}]}""")]
    [InlineData("""{"effects":[{"handle":{"id":5},"overrides":{"tint":{"x":2}}}]}""")]
    public void SlotsAreWrittenAsTheyWereRead(string file)
    {
        using TestRun run = new();
        JsonFormat json = run.Get<JsonFormat>();
        PostProcessing read = json.Read<PostProcessing>(Encoding.UTF8.GetBytes(file)).Value;

        Result<JsonElement> written = json.Write(read, typeof(PostProcessing), includesDefaults: false);

        Assert.Equal(file, written.Value.GetRawText());
    }

    [Fact]
    public void AReadFailsForMoreSlotsThanTheCapacity()
    {
        using TestRun run = new();
        byte[] file =
            """{"effects":[{"id":1},{"id":2},{"id":3},{"id":4},{"id":5},{"id":6},{"id":7},{"id":8},{"id":9}]}"""u8.ToArray();

        Result<PostProcessing> read = run.Get<JsonFormat>().Read<PostProcessing>(file);

        Assert.Contains($"at most {MaterialSlots.Capacity}", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SlotsWithAnotherMaterialInTheLastSlotAreNotEqual()
    {
        MaterialSlots first = default;
        first[7] = new MaterialInstance { Handle = new AssetHandle<Material>(1) };
        MaterialSlots second = default;
        second[7] = new MaterialInstance { Handle = new AssetHandle<Material>(2) };

        bool areEqual = first == second;

        Assert.False(areEqual);
    }
}
