using System.Text;
using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests.Commands;

/// <summary>
/// <c>export</c> writes an asset to a file.
/// </summary>
public sealed class ExportCommandTests
{
    [Fact]
    public void ExportWritesTheAssetAtAPathToTheNamedFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, "{}");

        cli.Enter("export Tests/Ramp.curve Tests/Copy.curve");

        Assert.True(cli.Run.Files.FileExists("Tests/Copy.curve"));
    }

    [Fact]
    public void ExportWritesTheAssetOfAnIdToTheNamedFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Ramp.curve", 7, "{}");

        cli.Enter("export 7 Tests/Copy.curve");

        Assert.True(cli.Run.Files.FileExists("Tests/Copy.curve"));
    }

    [Fact]
    public void ExportOfAnAssetThatTheRunDoesNotHaveWritesNoFile()
    {
        using CliRun cli = new();

        cli.Enter("export Tests/Ramp.curve Tests/Copy.curve");

        Assert.False(cli.Run.Files.FileExists("Tests/Copy.curve"));
    }

    [Fact]
    public void ExportWithTheDefaultsOptionWritesAValueThatHoldsItsDefault()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Material>("Carpet.mat", 7, """{"shader":{"id":9}}""");

        cli.Enter("export Tests/Carpet.mat --defaults");

        JsonNode? file = JsonNode.Parse(
            Encoding.UTF8.GetString(cli.Run.Files.ReadBytes("Tests/Carpet.mat").Value ?? [])
        );
        Assert.Equal("opaque", (string?)file?["transparency"]);
    }
}
