using Magic.Graphics.Api;
using Xunit;

namespace Magic.Tests.Graphics.Api;

/// <summary>
/// The targets of a draw pass: one color with no array, or a list of colors.
/// </summary>
public sealed class GpuRenderTargetsTests
{
    [Fact]
    public void TheOneColorIsTheFirstTarget()
    {
        GpuRenderTargets targets = new() { Color = new GpuTarget { Texture = new GpuTexture(7) } };

        GpuTarget target = targets.GetColorTarget(0);

        Assert.Equal((1, new GpuTexture(7)), (targets.ColorCount, target.Texture));
    }

    [Fact]
    public void AListOfColorsKeepsItsOrder()
    {
        GpuRenderTargets targets = new()
        {
            Colors = [new GpuTarget { Texture = new GpuTexture(3) }, new GpuTarget { Texture = new GpuTexture(4) }],
        };

        GpuTarget target = targets.GetColorTarget(1);

        Assert.Equal((2, new GpuTexture(4)), (targets.ColorCount, target.Texture));
    }
}
