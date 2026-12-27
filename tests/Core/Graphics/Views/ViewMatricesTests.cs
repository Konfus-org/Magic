using System.Numerics;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.Tests.Graphics.Views;

/// <summary>
/// The projection of a camera: reversed, with no far plane.
/// </summary>
public sealed class ViewMatricesTests
{
    [Theory]
    [InlineData(0.5f, 1)]
    [InlineData(5, 0.1f)]
    [InlineData(5000, 0.0001f)]
    public void TheDepthFallsFromOneAtTheNearPlaneToZeroFarAway(float distance, float depth)
    {
        Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(1, 1, near: 0.5f);

        Vector4 clip = Vector4.Transform(new Vector4(0, 0, distance, 1), clipFromView);

        Assert.Equal(depth, clip.Z / clip.W, tolerance: 0.00001f);
    }

    [Fact]
    public void TheEdgeOfTheViewIsAtItsAngleAndItsShape()
    {
        // 90 degrees from the bottom to the top, and two times as wide.
        Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(MathF.PI / 2, 2, near: 0.1f);

        Vector4 clip = Vector4.Transform(new Vector4(20, 10, 10, 1), clipFromView);

        Assert.Equal(0, (new Vector2(1, 1) - (new Vector2(clip.X, clip.Y) / clip.W)).Length(), tolerance: 0.0001f);
    }
}
