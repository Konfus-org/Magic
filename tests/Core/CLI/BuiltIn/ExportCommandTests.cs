using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>export</c> writes an asset to a file.
/// </summary>
public sealed class ExportCommandTests
{
    [Fact]
    public void ExportWritesTheAssetAtAPathToTheNamedFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, """{"keys":[{"at":1,"value":2}]}""");

        cli.Enter("export Tests/Ramp.curve Tests/Copy.curve");

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Copy.curve").Value);
        Assert.Equal(2, (float?)file?["keys"]?[0]?["value"]);
    }

    [Fact]
    public void ExportWritesTheAssetOfAnIdToTheNamedFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, """{"keys":[{"at":1,"value":2}]}""");

        cli.Enter("export 7 Tests/Copy.curve");

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Copy.curve").Value);
        Assert.Equal(2, (float?)file?["keys"]?[0]?["value"]);
    }

    [Fact]
    public void ExportOfAnAssetThatTheRunDoesNotHaveFailsWithItsPath()
    {
        using CliRun cli = new();

        cli.Enter("export Tests/Ramp.curve Tests/Copy.curve");

        Assert.Contains("Tests/Ramp.curve", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("export Tests/Ramp.curve", "{}")]
    [InlineData("export Tests/Ramp.curve --include-defaults", """{"keys":[]}""")]
    public void ExportWritesAValueThatHoldsItsDefaultOnlyWithTheDefaultsOption(string line, string expected)
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, """{"keys":[]}""");

        cli.Enter(line);

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Ramp.curve").Value);
        Assert.Equal(expected, file?.ToJsonString());
    }

    [Fact]
    public void ExportToAFileOfAnotherExtensionFailsWithTheFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, "{}");

        cli.Enter("export Tests/Ramp.curve Out/Ramp.blob");

        Assert.Contains("Out/Ramp.blob", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
