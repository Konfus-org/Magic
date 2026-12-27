using System.Numerics;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.Tests.Graphics.Views;

/// <summary>
/// The row of a view that does not move, such as a view of a light.
/// </summary>
public sealed class GpuViewTests
{
    [Fact]
    public void TheMatricesBackAreTheInverses()
    {
        Vector4 point = new(1, 2, 13, 1);

        GpuView view = Create(new Vector3(3, 4, 5));

        Vector4 clip = Vector4.Transform(point, view.ClipFromWorld);
        Vector4 back = Vector4.Transform(clip, view.WorldFromClip);
        Vector4 inView = Vector4.Transform(Vector4.Transform(point, view.ViewFromWorld), view.WorldFromView);
        Assert.Equal(0, (point - (back / back.W)).Length(), tolerance: 0.001f);
        Assert.Equal(0, (point - inView).Length(), tolerance: 0.001f);
    }

    [Fact]
    public void ThePositionIsThatOfTheView()
    {
        GpuView view = Create(new Vector3(3, 4, 5));

        Assert.Equal(new Vector3(3, 4, 5), view.WorldPosition);
    }

    [Fact]
    public void TheViewBeforeIsTheSame()
    {
        GpuView view = Create(new Vector3(3, 4, 5));

        Assert.Equal(
            (view.ClipFromWorld, view.ViewFromWorld),
            (view.PreviousClipFromWorld, view.PreviousViewFromWorld)
        );
    }

    private static GpuView Create(Vector3 position)
    {
        Matrix4x4 viewFromWorld = Matrix4x4.CreateTranslation(-position);
        Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(MathF.PI / 2, 1, near: 0.1f);

        return GpuView.CreateStill(
            viewFromWorld,
            clipFromView,
            viewFromWorld * clipFromView,
            size: 256,
            exposure: 1,
            frameCount: 0
        );
    }
}
