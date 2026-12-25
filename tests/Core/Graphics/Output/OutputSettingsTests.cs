using System.Linq;
using Magic.Graphics.Output;
using Magic.Media;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Output;

/// <summary>
/// The output settings keep each value in its range, and keep the palette as the screen shows it, with the mean
/// distance between its colours.
/// </summary>
public sealed class OutputSettingsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 8)]
    public void ColorBitsOutOfRangeBecomeTheNearestInRange(int given, int kept)
    {
        OutputSettings output = new(new Log()) { ColorBits = given };

        Assert.Equal(kept, output.ColorBits);
    }

    [Fact]
    public void ANegativeCoverFadeBecomesNoFade()
    {
        OutputSettings output = new(new Log()) { CoverFadeSec = -1 };

        Assert.Equal(0, output.CoverFadeSec);
    }

    [Fact]
    public void APaletteKeepsNoMoreColoursThanItsLimit()
    {
        OutputSettings output = new(new Log())
        {
            Palette = [.. Enumerable.Repeat(new Color(1, 1, 1), OutputSettings.MaxPaletteColors + 1)],
        };

        Assert.Equal(OutputSettings.MaxPaletteColors, output.Palette.Length);
    }

    [Fact]
    public void APaletteThatIsNotSetIsEmpty()
    {
        OutputSettings output = new(new Log()) { Palette = default };

        Assert.Empty(output.Palette);
    }

    [Fact]
    public void TheStepOfAPaletteIsTheDistanceBetweenItsColours()
    {
        OutputSettings output = new(new Log()) { Palette = [new Color(0, 0, 0), new Color(1, 0, 0)] };

        Assert.Equal(1, output.EncodedStep, tolerance: 0.001f);
    }

    [Fact]
    public void APaletteOfOneColourHasNoStep()
    {
        OutputSettings output = new(new Log()) { Palette = [new Color(0, 0, 0), new Color(1, 0, 0)] };

        output.Palette = [new Color(1, 1, 1)];

        Assert.Equal(0, output.EncodedStep);
    }
}
