using System.Drawing;
using System.Numerics;
using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The numbers of the bloom: the size of its largest level, its threshold, and what each level adds.
/// </summary>
public sealed class BloomTests
{
    [Theory]
    [InlineData(1920, 1080, 910)]
    [InlineData(1080, 1920, 288)]
    [InlineData(1, 2000, 1)]
    public void TheBloomIs512HighAndKeepsTheShapeOfThePicture(int width, int height, int bloomWidth)
    {
        (Size size, _) = Bloom.GetTextureSize(new Size(width, height));

        Assert.Equal(new Size(bloomWidth, 512), size);
    }

    [Theory]
    [InlineData(0.5f, 1, 2)]
    [InlineData(4, 0, 4)]
    public void ASoftThresholdStartsAKneeBelowIt(float softness, float start, float width)
    {
        BloomEffect bloom = new() { Threshold = 2, ThresholdSoftness = softness };

        Vector4 numbers = Bloom.GetThresholdPrecomputations(bloom);

        // The softness ends at 1, so the knee is no wider than the threshold.
        Assert.Equal(new Vector3(2, start, width), new Vector3(numbers.X, numbers.Y, numbers.Z));
    }

    [Theory]
    [InlineData(0, 0.25f)]
    [InlineData(2, 1.75f)]
    [InlineData(4, 2.25f)]
    public void TheBoostGrowsToTheSmallestLevel(float level, float factor)
    {
        BloomEffect bloom = new()
        {
            Intensity = 0.25f,
            LowFrequencyBoost = 2,
            LowFrequencyBoostCurvature = 0.5f,
            HighPassFrequency = 1,
        };

        float got = Bloom.ComputeBlendFactor(bloom, level, maxMip: 4);

        Assert.Equal(factor, got, tolerance: 0.0001f);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 0.5f)]
    [InlineData(4, 0)]
    public void TheLevelsPastTheHighPassFade(float level, float factor)
    {
        BloomEffect bloom = new() { Intensity = 1, HighPassFrequency = 0.5f };

        float got = Bloom.ComputeBlendFactor(bloom, level, maxMip: 4);

        Assert.Equal(factor, got, tolerance: 0.0001f);
    }
}
