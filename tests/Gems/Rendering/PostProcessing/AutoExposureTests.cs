using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The numbers of the eye's adaptation, from the values of its effect.
/// </summary>
public sealed class AutoExposureTests
{
    [Theory]
    [InlineData(-8, 8, 0)]
    [InlineData(1, 4, 1)]
    [InlineData(-4, -2, -2)]
    public void TheFirstExposureStaysInTheLimits(float minEv, float maxEv, float exposure)
    {
        AutoExposureEffect effect = new() { MinEv = minEv, MaxEv = maxEv };

        float got = AutoExposure.GetInitialState(effect);

        Assert.Equal(exposure, got);
    }

    [Fact]
    public void TheHistogramSpansTheLimits()
    {
        AutoExposureEffect effect = new() { MinEv = -3, MaxEv = 5 };

        AutoExposureConstants constants = AutoExposure.CreateConstants(effect);

        Assert.Equal((-3, 8, 0.125f), (constants.MinLogLum, constants.LogLumRange, constants.InvLogLumRange));
    }

    [Fact]
    public void ABrighterPictureMovesTheExposureAtTheSpeedOfTheEffect()
    {
        AutoExposureEffect effect = new()
        {
            MaxEv = 1,
            SpeedBrighten = 3,
            SpeedDarken = 2,
        };

        AutoExposureConstants constants = AutoExposure.CreateConstants(effect);

        Assert.Equal((3, 2), (constants.SpeedUp, constants.SpeedDown));
    }
}
