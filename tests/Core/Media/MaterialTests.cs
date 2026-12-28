using System.Text;
using System.Text.Json;
using Magic.Files;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// The file of a material.
/// </summary>
public sealed class MaterialTests
{
    [Fact]
    public void AMaterialIsWrittenWithItsParamsInTheOrderOfItsFile()
    {
        const string Params =
            """{"color":{"r":1},"roughness":{"x":1},"metalness":{"x":1},"emissive":{"x":2},"clarity":{"x":3}}""";
        JsonDialect json = JsonDialect.CreateCore();
        byte[] file = Encoding.UTF8.GetBytes($$"""{"shader":{"id":10001},"params":{{Params}}}""");
        Material material = Assert.IsType<Material>(json.Read<Material>(file).Value);

        JsonElement written = json.Write(material, typeof(Material), includesDefaults: false).Value;

        Assert.Equal(Params, written.GetProperty("params").GetRawText());
    }

    [Fact]
    public void AFileThatNamesAParamTwoTimesGivesTheLastValue()
    {
        byte[] file = """{"shader":{"id":10001},"params":{"color":{"r":1},"color":{"r":0.5}}}"""u8.ToArray();

        Material? material = JsonDialect.CreateCore().Read<Material>(file).Value;

        Assert.Equal(0.5f, material?.Params["color"].R);
    }

    [Fact]
    public void AFileWithAParamThatIsNullDoesNotRead()
    {
        byte[] file = """{"shader":{"id":10001},"params":{"color":null}}"""u8.ToArray();

        Result<Material> read = JsonDialect.CreateCore().Read<Material>(file);

        Assert.Contains("color", read.Error, StringComparison.Ordinal);
    }
}
