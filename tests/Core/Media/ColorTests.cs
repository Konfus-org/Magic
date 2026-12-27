using Magic.Media;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// A linear color as the display takes it.
/// </summary>
public sealed class ColorTests
{
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0.002f, 0.02584f)]
    [InlineData(0.5f, 0.735357f)]
    [InlineData(7, 1)]
    public void EncodeSrgbGivesTheCurveOfSrgbBetweenZeroAndOne(float linear, float expected)
    {
        float encoded = Color.EncodeSrgb(linear);

        Assert.Equal(expected, encoded, 0.00001f);
    }
}
