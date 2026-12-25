using System.Linq;
using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material params of one slot in a file: an object with one key for each param.
/// </summary>
public sealed class MaterialOverridesJsonConverterTests
{
    [Fact]
    public void OverridesAreReadAsTheyWereWritten()
    {
        MaterialOverrides overrides = default;
        overrides["tint"] = new MaterialParam { X = 2 };
        JsonElement written = Json.Write(overrides, typeof(MaterialOverrides)).Value;

        Result<object> read = Json.Read(written, typeof(MaterialOverrides));

        Assert.Equal(overrides, read.Value);
    }

    [Fact]
    public void AReadFailsForANameThatDoesNotFit()
    {
        JsonElement json = JsonElement.Parse("""{ "a_name_of_17_char": {} }""");

        Result<object> read = Json.Read(json, typeof(MaterialOverrides));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadFailsForMoreParamsThanTheCapacity()
    {
        IEnumerable<string> names = Enumerable
            .Range(0, MaterialOverrides.Capacity + 1)
            .Select(i => $"\"param{i}\": {{}}");
        JsonElement json = JsonElement.Parse($"{{ {string.Join(',', names)} }}");

        Result<object> read = Json.Read(json, typeof(MaterialOverrides));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadFailsForAValueThatIsNotAnObject()
    {
        Result<object> read = Json.Read(JsonElement.Parse("[]"), typeof(MaterialOverrides));

        Assert.False(read.Ok);
    }
}
