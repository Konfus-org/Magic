using System.Linq;
using System.Numerics;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// The parts of a mesh: the triangles that share the position of a corner are one part.
/// </summary>
public sealed class MeshPartsTests
{
    [Fact]
    public void TrianglesThatShareNoPositionAreAPartEach()
    {
        Vertex[] vertices = CreateTriangles(Vector3.Zero, new Vector3(10, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2, 3, 4, 5]);

        Assert.Equal([0, 1], parts.TriangleParts);
    }

    [Fact]
    public void TrianglesWithACornerAtOnePositionAreOnePart()
    {
        // The second triangle starts where the first has its second corner, as a vertex of its own.
        Vertex[] vertices = CreateTriangles(Vector3.Zero, new Vector3(3, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2, 3, 4, 5]);

        Assert.Equal([0, 0], parts.TriangleParts);
    }

    [Fact]
    public void ATriangleThatTouchesTwoPartsMakesThemOne()
    {
        Vertex[] vertices = CreateTriangles(Vector3.Zero, new Vector3(10, 0, 0));

        // The last triangle has one corner of each of the others.
        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2, 3, 4, 5, 2, 0, 3]);

        Assert.Equal([0, 0, 0], parts.TriangleParts);
    }

    [Fact]
    public void EachPartHasTheAreaOfItsTriangles()
    {
        Vertex[] vertices = CreateTriangles(Vector3.Zero, new Vector3(10, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2, 3, 4, 5, 3, 4, 5]);

        Assert.Equal([4.5, 9], parts.Areas);
    }

    [Fact]
    public void TheCenterOfAPartIsTheCentroidOfItsTriangles()
    {
        Vertex[] vertices = CreateTriangles(new Vector3(10, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2]);

        Assert.Equal(new Vector3(11, 1, 0), Assert.Single(parts.Centers));
    }

    [Fact]
    public void TheCenterOfAPartWithNoAreaIsItsFirstCorner()
    {
        Vertex[] vertices = CreateTriangles(new Vector3(10, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [1, 1, 1]);

        Assert.Equal(new Vector3(13, 0, 0), Assert.Single(parts.Centers));
    }

    [Fact]
    public void TheRadiusOfAPartIsTheDistanceFromItsCenterToItsFarthestCorner()
    {
        Vertex[] vertices = CreateTriangles(new Vector3(10, 0, 0));

        MeshParts parts = MeshParts.Create(vertices, [0, 1, 2]);

        Assert.Equal(MathF.Sqrt(5), Assert.Single(parts.Radii), 0.0001f);
    }

    [Fact]
    public void OnlyAPartThatIsSmallBesideTheMeshIsSmall()
    {
        // The parts are of one size, so the distance between them makes them small.
        Vertex[] near = CreateTriangles(Vector3.Zero, new Vector3(10, 0, 0));
        Vertex[] far = CreateTriangles(Vector3.Zero, new Vector3(1000, 0, 0));
        MeshParts[] meshes = [MeshParts.Create(near, [0, 1, 2, 3, 4, 5]), MeshParts.Create(far, [0, 1, 2, 3, 4, 5])];

        bool[] areSmall = [.. meshes.Select(static mesh => mesh.IsSmall(0))];

        Assert.Equal([false, true], areSmall);
    }

    // A triangle at each place, with two sides of 3 along X and Y.
    private static Vertex[] CreateTriangles(params Vector3[] places) =>
        [
            .. places.SelectMany(static place =>
                new[]
                {
                    new Vertex { Position = place },
                    new Vertex { Position = place + new Vector3(3, 0, 0) },
                    new Vertex { Position = place + new Vector3(0, 3, 0) },
                }
            ),
        ];
}
