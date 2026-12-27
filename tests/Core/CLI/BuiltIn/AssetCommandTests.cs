using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>new asset</c> makes the file of an asset from Magic's default asset of its type.
/// </summary>
[Collection<ArchWorlds>]
public sealed class AssetCommandTests
{
    [Fact]
    public void NewAssetOverAFileThatExistsMakesNoAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Tree.prefab");

        Assert.Empty(cli.Terminal.Results);
    }

    [Fact]
    public void NewAssetOfATypeWithNoDefaultAssetMakesNoFile()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Oak.prefab");

        Assert.False(cli.Run.Files.FileExists("Tests/Oak.prefab"));
    }
}
