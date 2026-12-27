using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Graphics.Api;

/// <summary>
/// The kind of a pass, which its shaders tell.
/// </summary>
public sealed class GpuPassTests
{
    [Theory]
    [InlineData(false, false, GpuPassKind.Transfer)]
    [InlineData(true, false, GpuPassKind.Compute)]
    [InlineData(false, true, GpuPassKind.Draw)]
    public void TheShadersOfAPassTellItsKind(bool hasShader, bool hasDrawShaders, GpuPassKind kind)
    {
        ShaderEntry entry = new()
        {
            Module = new AssetHandle<Shader>(1),
            Name = "Fill",
            Stage = ShaderStage.Compute,
        };
        GpuPass pass = new()
        {
            Name = "Fill",
            Shader = hasShader ? entry : null,
            DrawShaders = hasDrawShaders ? new DrawShaders(entry, entry) : null,
        };

        GpuPassKind told = pass.Kind;

        Assert.Equal(kind, told);
    }
}
