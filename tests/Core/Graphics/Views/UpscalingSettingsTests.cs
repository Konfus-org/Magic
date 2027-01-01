using System.Drawing;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.Tests.Graphics.Views;

/// <summary>
/// The size of the picture that a view draws, for each filter.
/// </summary>
/// <remarks>
/// The temporal filter draws at a scale of the target, and each other filter draws a smaller picture. The picture keeps
/// the shape of the target.
/// </remarks>
public sealed class UpscalingSettingsTests
{
    [Fact]
    public void TheTemporalFilterDrawsTheTargetAtAScale()
    {
        UpscalingSettings upscaling = new() { To = new Size(2560, 1440), Filter = UpscalingFilter.Temporal };
        ViewSettings view = new() { Resolution = new Size(1280, 720) };

        (Size picture, float renderScale) = upscaling.GetPictureSize(view.Resolution, window: null);

        Assert.Equal((new Size(2560, 1440), 0.5f), (picture, renderScale));
    }

    [Fact]
    public void ALinearFilterDrawsAPictureOfTheResolution()
    {
        UpscalingSettings upscaling = new() { To = new Size(2560, 1440), Filter = UpscalingFilter.Linear };
        ViewSettings view = new() { Resolution = new Size(1280, 720) };

        (Size picture, float renderScale) = upscaling.GetPictureSize(view.Resolution, window: null);

        Assert.Equal((new Size(1280, 720), 1f), (picture, renderScale));
    }

    [Fact]
    public void ThePictureKeepsTheShapeOfTheTarget()
    {
        UpscalingSettings upscaling = new() { To = new Size(2000, 1000), Filter = UpscalingFilter.Linear };
        ViewSettings view = new() { Resolution = new Size(1000, 1000) };

        (Size picture, _) = upscaling.GetPictureSize(view.Resolution, window: null);

        Assert.Equal(new Size(1000, 500), picture);
    }

    [Fact]
    public void AResolutionLargerThanTheTargetDrawsTheTarget()
    {
        UpscalingSettings upscaling = new() { To = new Size(1280, 720), Filter = UpscalingFilter.Linear };
        ViewSettings view = new() { Resolution = new Size(1920, 1080) };

        (Size picture, _) = upscaling.GetPictureSize(view.Resolution, window: null);

        Assert.Equal(new Size(1280, 720), picture);
    }

    [Fact]
    public void WithUpscalingOffTheTargetIsTheWindow()
    {
        UpscalingSettings upscaling = new() { Enabled = false, To = new Size(2560, 1440) };
        ViewSettings view = new() { Resolution = new Size(1920, 1080) };

        (Size picture, _) = upscaling.GetPictureSize(view.Resolution, window: new Size(800, 450));

        Assert.Equal(new Size(800, 450), picture);
    }

    [Fact]
    public void WithNoResolutionThePictureIsTheTarget()
    {
        UpscalingSettings upscaling = new() { To = new Size(2560, 1440), Filter = UpscalingFilter.Linear };
        ViewSettings view = new() { Resolution = Size.Empty };

        (Size picture, _) = upscaling.GetPictureSize(view.Resolution, window: null);

        Assert.Equal(new Size(2560, 1440), picture);
    }
}
