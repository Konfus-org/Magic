using System.Linq;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Output;

/// <summary>
/// The output settings keep each value in its range, and keep the palette as the screen shows it, with the mean
/// distance between its colors.
/// </summary>
public sealed class OutputSettingsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 8)]
    public void ColorBitsOutOfRangeBecomeTheNearestInRange(int given, int kept)
    {
        OutputSettings output = new(new Log(new FakeTime())) { ColorBits = given };

        Assert.Equal(kept, output.ColorBits);
    }

    [Fact]
    public void ANegativeCoverFadeBecomesNoFade()
    {
        OutputSettings output = new(new Log(new FakeTime())) { CoverFadeSec = -1 };

        Assert.Equal(0, output.CoverFadeSec);
    }

    [Fact]
    public void APaletteKeepsTheFirstColorsUpToItsLimit()
    {
        Color[] given =
        [
            .. Enumerable.Range(0, OutputSettings.MaxPaletteColors + 1).Select(static i => new Color(i / 255f, 0, 0)),
        ];

        OutputSettings output = new(new Log(new FakeTime())) { Palette = [.. given] };

        Assert.Equal(given[..OutputSettings.MaxPaletteColors], output.Palette);
    }

    [Fact]
    public void APaletteThatIsNotSetIsEmpty()
    {
        OutputSettings output = new(new Log(new FakeTime())) { Palette = default };

        Assert.Empty(output.Palette);
    }

    [Fact]
    public void TheStepOfAPaletteIsTheDistanceBetweenItsColors()
    {
        OutputSettings output = new(new Log(new FakeTime())) { Palette = [new Color(0, 0, 0), new Color(1, 0, 0)] };

        Assert.Equal(1, output.EncodedStep, tolerance: 0.001f);
    }

    [Fact]
    public void APaletteOfOneColorHasNoStep()
    {
        OutputSettings output = new(new Log(new FakeTime())) { Palette = [new Color(0, 0, 0), new Color(1, 0, 0)] };

        output.Palette = [new Color(1, 1, 1)];

        Assert.Equal(0, output.EncodedStep);
    }
}
