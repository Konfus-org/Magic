using System.Numerics;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The clusters of a view, each with the lights that reach it.
/// </summary>
/// <remarks>
/// The view of each test is 1280 x 720 with 90 degrees from its bottom to its top, at the origin, and looks along +Z.
/// It has 17 x 9 clusters in each of its 24 slices. Before a frame has lights, slice 8 is from 25 to 32 meters.
/// </remarks>
public sealed class ClustersTests
{
    private static readonly Vector2 _screen = new(1280, 720);

    [Fact]
    public void ASmallPointLightIsInTheClusterOfItsPlace()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreatePoint(new Vector3(0, 0, 30), 0.1f)]);

        Assert.Equal([0u], assigned.GetLights(8, 4, 8));
    }

    [Fact]
    public void ASmallPointLightIsInNoOtherCluster()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreatePoint(new Vector3(0, 0, 30), 0.1f)]);

        Assert.Single(assigned.Indices);
    }

    [Fact]
    public void ALightOnTheRightIsInAClusterOfTheRight()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreatePoint(new Vector3(30, 20, 30), 0.1f)]);

        // A view of 16 x 9 reaches 53 meters to the side and 30 meters up at 30 meters. The first row is the top one.
        Assert.Equal([0u], assigned.GetLights(13, 1, 8));
    }

    [Fact]
    public void ALightBehindTheViewIsInNoCluster()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreatePoint(new Vector3(0, 0, -30), 1)]);

        Assert.Empty(assigned.Indices);
    }

    [Fact]
    public void ALightThatReachesTheWholeViewIsInEachCluster()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreatePoint(Vector3.Zero, 10_000)]);

        Assert.Equal(17 * 9 * 24, assigned.Indices.Length);
    }

    [Fact]
    public void ASpotLightIsNotInAClusterBehindIt()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreateSpot(new Vector3(0, 0, 30), 25)]);

        // Slice 4 is from 10 to 13 meters, in the range of the light.
        Assert.Empty(assigned.GetLights(8, 4, 4));
    }

    [Fact]
    public void ASpotLightIsInAClusterInItsCone()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreateSpot(new Vector3(0, 0, 30), 25)]);

        // Slice 10 is from 40 to 50 meters.
        Assert.Equal([0u], assigned.GetLights(8, 4, 10));
    }

    [Fact]
    public void TheLightsOfAClusterStayInTheirOrder()
    {
        Clusters clusters = new();
        Vector3 place = new(0, 0, 30);

        Assigned assigned = Assign(
            clusters,
            [CreatePoint(place, 0.1f), CreatePoint(place, 0.1f), CreateSpot(place, 25)]
        );

        Assert.Equal([0u, 1u, 2u], assigned.GetLights(8, 4, 8));
    }

    [Fact]
    public void AClusterCountsTheLightsOfEachKind()
    {
        Clusters clusters = new();
        Vector3 place = new(0, 0, 30);

        Assigned assigned = Assign(
            clusters,
            [CreatePoint(place, 0.1f), CreatePoint(place, 0.1f), CreateSpot(place, 25), CreateRect(place, 0.1f)],
            hasAreaLightLuts: true
        );

        UInt4 cluster = assigned.GetCluster(8, 4, 8);
        Assert.Equal((2u, 1u, 1u), (cluster.Y, cluster.Z, cluster.W));
    }

    [Fact]
    public void ARectLightWithNoTableIsInNoCluster()
    {
        Clusters clusters = new();

        Assigned assigned = Assign(clusters, [CreateRect(new Vector3(0, 0, 30), 0.1f)], hasAreaLightLuts: false);

        Assert.Empty(assigned.Indices);
    }

    [Fact]
    public void TheSlicesEndAtTheFarthestLightOfTheFrameBefore()
    {
        Clusters clusters = new();
        GpuLight light = CreatePoint(new Vector3(0, 0, 90), 10);
        Assign(clusters, [light]);

        Assigned assigned = Assign(clusters, [light]);

        // The factors give a depth its slice: 100 meters is the end of the last but one.
        Vector4 factors = assigned.Factors;
        Assert.Equal(24, (MathF.Log(100) * factors.Z) - factors.W + 1, tolerance: 0.001f);
    }

    private static Assigned Assign(Clusters clusters, ReadOnlySpan<GpuLight> lights, bool hasAreaLightLuts = false)
    {
        Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(
            MathF.PI / 2,
            _screen.X / _screen.Y,
            near: 0.1f
        );
        (UInt3 dimensions, Vector4 factors, int count) = clusters.Assign(
            Matrix4x4.Identity,
            clipFromView,
            _screen,
            GpuFrustum.FromClipFromWorld(clipFromView),
            lights,
            hasAreaLightLuts
        );
        UInt4[] rows = new UInt4[dimensions.X * dimensions.Y * dimensions.Z * 2];
        uint[] indices = new uint[count];
        clusters.Write(dimensions, rows, indices);

        return new Assigned(dimensions, factors, rows, indices);
    }

    private static GpuLight CreatePoint(Vector3 position, float range) =>
        new() { PositionRadius = new Vector4(position, 0), Range = range };

    // A spot light that shines along +Z, with 30 degrees from its axis to its edge.
    private static GpuLight CreateSpot(Vector3 position, float range) =>
        CreatePoint(position, range) with
        {
            LightCustomData = new Vector4(0, 1, 0, 0),
            SpotLightTanAngle = MathF.Tan(MathF.PI / 6),
        };

    private static GpuLight CreateRect(Vector3 position, float range) =>
        CreatePoint(position, range) with
        {
            Flags = GpuLight.RectLight,
        };

    // The clusters as the shader reads them.
    private sealed record Assigned(UInt3 Dimensions, Vector4 Factors, UInt4[] Rows, uint[] Indices)
    {
        // The offset of the lights of a cluster, and its count of point, spot and rect lights.
        public UInt4 GetCluster(uint x, uint y, uint z) => Rows[((((y * Dimensions.X) + x) * Dimensions.Z) + z) * 2];

        public uint[] GetLights(uint x, uint y, uint z)
        {
            UInt4 cluster = GetCluster(x, y, z);

            return Indices[(int)cluster.X..(int)(cluster.X + cluster.Y + cluster.Z + cluster.W)];
        }
    }
}
