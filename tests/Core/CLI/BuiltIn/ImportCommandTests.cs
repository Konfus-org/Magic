using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>import</c> copies a file into the project as an asset.
/// </summary>
[Collection<ArchWorlds>]
public sealed class ImportCommandTests
{
    private const string Outside = "Downloads/Oak.prefab";

    [Fact]
    public void ImportCopiesTheFileIntoTheFolderOfTheProject()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.True(cli.Run.Files.FileExists("Tests/Oak.prefab"));
    }

    [Fact]
    public void ImportPrintsThePathOfTheNewAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal("Tests/Oak.prefab", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void ImportGivesTheNewAssetTheTypeOfTheFilesWithItsExtension()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal(nameof(Prefab), (string?)cli.LastResult?["type"]);
    }

    [Fact]
    public void ImportIntoAFolderCopiesTheFileThere()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside} Trees");

        Assert.True(cli.Run.Files.FileExists("Tests/Trees/Oak.prefab"));
    }

    [Fact]
    public void ImportOverAnAssetOfThatNameMakesNoAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.prefab", string.Empty);

        cli.Enter("import Downloads/Tree.prefab");

        Assert.Empty(cli.Terminal.Results);
    }

    [Fact]
    public void ImportOfAFileThatIsNotThereMakesNoAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter($"import {Outside}");

        Assert.Empty(cli.Terminal.Results);
    }

    [Fact]
    public void ImportWithTheReplaceOptionKeepsTheIdOfTheAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.prefab", string.Empty);

        cli.Enter("import Downloads/Tree.prefab --replace");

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
}
