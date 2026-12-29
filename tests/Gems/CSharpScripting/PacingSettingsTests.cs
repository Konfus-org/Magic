using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// The settings of the pacing, which refuse a value that would stop the scripts.
/// </summary>
public sealed class PacingSettingsTests
{
    [Fact]
    public void TheFullRateDistanceIsAtLeastOneMetre()
    {
        PacingSettings settings = new() { FullRateMetres = 0 };

        Assert.Equal(1, settings.FullRateMetres);
    }

    [Fact]
    public void TheLongestIntervalIsAtLeastOneFrame()
    {
        PacingSettings settings = new() { MaxIntervalFrames = 0 };

        Assert.Equal(1, settings.MaxIntervalFrames);
    }
}
