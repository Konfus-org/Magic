using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>new asset</c> makes the file of an asset from Magic's default asset of its type.
/// </summary>
public sealed class AssetCommandTests
{
    [Fact]
    public void NewAssetOverAFileThatExistsFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Tree.prefab");

        Assert.Contains("Tests/Tree.prefab", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void NewAssetOfATypeWithNoDefaultAssetFailsWithTheType()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Oak.prefab");

        Assert.Contains(nameof(Prefab), Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
