using Magic.Media;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// How long a sound is.
/// </summary>
public sealed class AudioTests
{
    [Fact]
    public void TheSamplesOfEachChannelPlayAtTheSameTime()
    {
        Audio audio = new()
        {
            SampleRate = 4,
            Channels = 2,
            Samples = new float[24],
        };

        double duration = audio.DurationSec;

        Assert.Equal(3, duration);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(4, 0)]
    public void AudioWithNoRateOrNoChannelIsEmpty(int sampleRate, int channels)
    {
        Audio audio = new()
        {
            SampleRate = sampleRate,
            Channels = channels,
            Samples = new float[24],
        };

        double duration = audio.DurationSec;

        Assert.Equal(0, duration);
    }
}
