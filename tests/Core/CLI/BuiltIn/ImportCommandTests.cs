using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>import</c> copies a file into the project as an asset.
/// </summary>
public sealed class ImportCommandTests
{
    private const string Outside = "Downloads/Oak.domain";

    [Fact]
    public void ImportCopiesTheFileIntoTheFolderOfTheProject()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, "oak");

        cli.Enter($"import {Outside}");

        Assert.Equal("oak"u8.ToArray(), cli.Run.Files.ReadBytes("Tests/Oak.domain").Value);
    }

    [Fact]
    public void ImportPrintsThePathOfTheNewAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal("Tests/Oak.domain", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void ImportGivesTheNewAssetTheTypeOfTheFilesWithItsExtension()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal(nameof(Domain), (string?)cli.LastResult?["type"]);
    }

    [Fact]
    public void ImportIntoAFolderCopiesTheFileThere()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, "oak");

        cli.Enter($"import {Outside} Trees");

        Assert.Equal("oak"u8.ToArray(), cli.Run.Files.ReadBytes("Tests/Trees/Oak.domain").Value);
    }

    [Fact]
    public void ImportOverAnAssetOfThatNameFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.domain", string.Empty);

        cli.Enter("import Downloads/Tree.domain");

        Assert.Contains("Tests/Tree.domain", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportOfAFileThatIsNotThereFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter($"import {Outside}");

        Assert.Contains(Outside, Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportWithTheReplaceOptionKeepsTheIdOfTheAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.domain", string.Empty);

        cli.Enter("import Downloads/Tree.domain --replace");

        Assert.Equal(Scene.TreeId, (ulong?)cli.LastResult?["id"]);
    }

    [Fact]
    public void ImportWritesTheSettingsOfTheMetaOptionToTheSidecar()
    {
        // The type of a new file is that of the files with its extension.
        using CliRun cli = new([new TestAsset("Bark.png", 1, nameof(Texture))]);
        cli.Run.Files.WriteText("Downloads/Oak.png", string.Empty);

        cli.Enter("""import Downloads/Oak.png Textures --meta '{"usage": "mask"}'""");

        JsonNode? meta = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Textures/Oak.png.meta").Value);
        Assert.Equal("mask", (string?)meta?["usage"]);
    }

    [Fact]
    public void ImportOfAFileOfTheProjectMakesItAnAssetWhereItStands()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Curve>("Wave.curve", 7, "{}");
        cli.Run.Files.WriteText("Tests/Curves/Ramp.curve", "{}");

        cli.Enter("import Tests/Curves/Ramp.curve");

        Assert.Equal("Tests/Curves/Ramp.curve", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void ImportOfAFileThatNoAssetTypeReadsLeavesNoCopy()
    {
        using CliRun cli = new();
        cli.Run.Files.WriteText("Downloads/Notes.blob", "text");

        cli.Enter("import Downloads/Notes.blob");

        Assert.False(cli.Run.Files.FileExists("Tests/Notes.blob"));
    }

    [Fact]
    public void ImportWithTheReplaceOptionOverNoAssetFailsWithItsPath()
    {
        using CliRun cli = new();
        cli.Run.Files.WriteText("Downloads/Ramp.curve", "{}");

        cli.Enter("import Downloads/Ramp.curve --replace");

        Assert.Contains("Tests/Ramp.curve", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportWithAMetaOptionThatIsNoJsonFailsWithTheOption()
    {
        using CliRun cli = new();
        cli.Run.Files.WriteText("Downloads/Ramp.curve", "{}");

        cli.Enter("import Downloads/Ramp.curve --meta mask");

        Assert.Contains("--meta", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
