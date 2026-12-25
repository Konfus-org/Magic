using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests.Commands;

/// <summary>
/// <c>import</c> copies a file into the project as an asset.
/// </summary>
public sealed class ImportCommandTests
{
    private const string Outside = "Downloads/Oak.prefab";

    [Fact]
    public void ImportCopiesTheFileIntoTheFolderOfTheProject()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.Write(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.True(cli.Run.Files.FileExists("Tests/Oak.prefab"));
    }

    [Fact]
    public void ImportPrintsThePathOfTheNewAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.Write(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal("Tests/Oak.prefab", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void ImportGivesTheNewAssetTheTypeOfTheFilesWithItsExtension()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.Write(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal(nameof(Prefab), (string?)cli.LastResult?["type"]);
    }

    [Fact]
    public void ImportIntoAFolderCopiesTheFileThere()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.Write(Outside, string.Empty);

        cli.Enter($"import {Outside} Trees");

        Assert.True(cli.Run.Files.FileExists("Tests/Trees/Oak.prefab"));
    }

    [Fact]
    public void ImportOverAnAssetOfThatNameMakesNoAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.Write("Downloads/Tree.prefab", string.Empty);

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
}
