using System.Numerics;
using Magic.Media;
using Magic.Media.Pipeline;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// The file that an importer gets, with its import settings.
/// </summary>
public sealed class AssetFileTests
{
    [Fact]
    public void ImportGivesTheSettingsOfTheFile()
    {
        ModelImport settings = new() { Origin = new Vector3(1, 0, 0) };
        AssetFile file = new(1, "Tests/Tree.obj", default, settings);

        ModelImport read = file.Import<ModelImport>();

        Assert.Same(settings, read);
    }

    [Fact]
    public void ImportOfAnotherTypeThrowsWithThePathOfTheFile()
    {
        AssetFile file = new(1, "Tests/Tree.obj", default, null);

        void Import() => file.Import<ModelImport>();

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(Import);
        Assert.Contains("Tests/Tree.obj", thrown.Message, StringComparison.Ordinal);
    }
}
