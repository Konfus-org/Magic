using System.Numerics;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.Tests.Graphics.Views;

/// <summary>
/// The planes of a view, by which the culling leaves out what the view does not see.
/// </summary>
/// <remarks>
/// The view of the tests is at the origin, looks along +Z and sees 90 degrees on each axis from 1 meter on. So its side
/// planes are where X or Y is as large as Z.
/// </remarks>
public sealed class GpuFrustumTests
{
    [Theory]
    [InlineData(0, 0, 10, true)]
    [InlineData(20, 0, 10, false)]
    [InlineData(-20, 0, 10, false)]
    [InlineData(0, 20, 10, false)]
    [InlineData(0, -20, 10, false)]
    [InlineData(0, 0, -10, false)]
    public void AViewSeesOnlyASphereBetweenItsPlanes(float x, float y, float z, bool isSeen)
    {
        GpuFrustum frustum = Create();

        bool intersects = frustum.IntersectsSphere(new Vector3(x, y, z), radius: 1);

        Assert.Equal(isSeen, intersects);
    }

    [Theory]
    [InlineData(1.3f, false)]
    [InlineData(1.5f, true)]
    public void ASphereAcrossAPlaneIsSeen(float radius, bool isSeen)
    {
        GpuFrustum frustum = Create();

        // The center is the square root of 2 outside of the right plane.
        bool intersects = frustum.IntersectsSphere(new Vector3(12, 0, 10), radius);

        Assert.Equal(isSeen, intersects);
    }

    [Fact]
    public void AViewWithNoFarPlaneSeesEachDistance()
    {
        GpuFrustum frustum = Create();

        bool intersects = frustum.IntersectsSphere(new Vector3(0, 0, 1e7f), radius: 1);

        Assert.True(intersects);
    }

    [Theory]
    [InlineData(45, true)]
    [InlineData(55, false)]
    public void AFarPlaneEndsTheView(float z, bool isSeen)
    {
        GpuFrustum frustum = Create().WithFar(Matrix4x4.Identity, far: 50);

        bool intersects = frustum.IntersectsSphere(new Vector3(0, 0, z), radius: 1);

        Assert.Equal(isSeen, intersects);
    }

    [Fact]
    public void WithoutItsNearPlaneAViewSeesWhatIsBeforeIt()
    {
        // A box of 2 meters around the origin, from 10 to 20 meters along Z with a reversed depth.
        Matrix4x4 clipFromWorld = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, -0.1f, 0, 0, 0, 2, 1);
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(clipFromWorld);

        GpuFrustum open = frustum.WithoutNear();

        Assert.Equal(
            (false, true),
            (frustum.IntersectsSphere(Vector3.Zero, 1), open.IntersectsSphere(Vector3.Zero, 1))
        );
    }

    private static GpuFrustum Create() =>
        GpuFrustum.FromClipFromWorld(ViewMatrices.CreatePerspectiveInfiniteReverse(MathF.PI / 2, 1, near: 1));
}
