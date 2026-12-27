using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Shaders;

/// <summary>
/// The type that a material's shader gives to the shaders of the passes.
/// </summary>
public sealed class ShaderTypeArgumentTests
{
    [Fact]
    public void TheTypeOfAMaterialHasTheNameOfItsFile()
    {
        using TestRun run = new([new TestAsset("Water.slang", 5, nameof(Shader))]);
        AssetHandle<Shader> module = new(5);

        ShaderTypeArgument argument = ShaderTypeArgument.CreateForMaterial(run.Get<Assets>(), module);

        Assert.Equal(new ShaderTypeArgument(module, "Water"), argument);
    }
}
