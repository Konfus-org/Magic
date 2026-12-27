using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Shaders;

/// <summary>
/// The names that shaders import each other by, and the asset paths behind them.
/// </summary>
public sealed class ShaderModuleNamesTests
{
    [Fact]
    public void ADotInANameIsAFolder()
    {
        using TestRun run = new();

        string path = ShaderModuleNames.GetModulePath(run.Get<Assets>(), "Sky.Clouds.Noise");

        Assert.Equal("Sky/Clouds/Noise.slang", path);
    }

    [Fact]
    public void AModuleInTheFolderOfTheShadersIsFoundWithoutIt()
    {
        using TestRun run = new([new TestAsset("Shaders/Noise.slang", 5, nameof(Shader))]);

        string path = ShaderModuleNames.GetModulePath(run.Get<Assets>(), "Tests.Noise");

        Assert.Equal("Tests/Shaders/Noise.slang", path);
    }

    [Theory]
    [InlineData("Magic/Shaders/Core/Heap.slang", "Magic/Core/Heap")]
    [InlineData("Sky/Clouds/Noise.slang", "Sky/Clouds/Noise")]
    [InlineData("Sky/Clouds/Shaders/Noise.slang", "Sky/Clouds/Shaders/Noise")]
    public void ANameLeavesOutTheFolderOfTheShadersAndTheExtension(string path, string name)
    {
        string made = ShaderModuleNames.GetModuleName(path);

        Assert.Equal(name, made);
    }
}
