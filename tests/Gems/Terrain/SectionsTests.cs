using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Terrain.Tests;

/// <summary>
/// The sections that a terrain model is cut into: which triangles each one holds, and where its vertices are.
/// </summary>
/// <remarks>
/// The hill of each test is a few small triangles, each around the middle that the test gives.
/// </remarks>
public sealed class SectionsTests
{
    // The most triangles that a node of a section holds before it splits.
    private const int TrianglesPerNode = 8192;

    [Fact]
    public void ASectionHoldsOnlyTheTrianglesWithTheirCenterInItsColumn()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill(new Vector3(2, 0, 2), new Vector3(12, 5, 2), new Vector3(2, 0, 12));

        Result<Model> section = sections.Generate(hill, "Hill", "10/1_0");

        Assert.Equal([new Vector3(2, 5, 2)], GetCenters(section));
    }

    [Fact]
    public void ASectionBelowTheOriginHoldsTheTrianglesOfItsColumn()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill(new Vector3(2, 0, 2), new Vector3(-2, 0, -14));

        Result<Model> section = sections.Generate(hill, "Hill", "10/-1_-2");

        Assert.Equal([new Vector3(8, 0, 6)], GetCenters(section));
    }

    [Fact]
    public void TheOriginOfASectionIsTheCornerOfItsColumnFromTheOriginOfTheSource()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = new() { Meshes = [CreateMesh(0, new Vector3(12, 0, 22))], Origin = new Vector3(1, 2, 3) };

        Result<Model> section = sections.Generate(hill, "Hill", "10/1_2");

        Assert.Equal(new Vector3(11, 2, 23), section.Value?.Origin);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10")]
    [InlineData("10/1")]
    [InlineData("10/1_2_3")]
    [InlineData("10/1_b")]
    [InlineData("10/a_2")]
    [InlineData("wide/1_2")]
    [InlineData("0/1_2")]
    [InlineData("-10/1_2")]
    [InlineData("Infinity/1_2")]
    public void ANameThatIsNoSizeAndPlaceIsRefused(string name)
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill(new Vector3(12, 0, 22));

        Result<Model> section = sections.Generate(hill, "Hill", name);

        Assert.Contains($"\"{name}\" names no section", section.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AColumnWithNoTriangleGivesNoSection()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill(new Vector3(2, 0, 2));

        Result<Model> section = sections.Generate(hill, "Hill", "10/1_0");

        Assert.Contains("no triangle", section.Error, StringComparison.Ordinal);
    }

    // The renderer puts each vertex on a grid of its mesh. The left triangle is large and the right one is small, so
    // the grids of their sections differ.
    [Fact]
    public void TwoNeighborsDrawTheVertexThatTheyShareAtOnePlace()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Vector3 shared = new(10.300049f, 1.2345678f, 3.7654321f);
        Model hill = CreateModel(
            [new Vector3(0, 0, 0), new Vector3(0, 0, 9), shared],
            [shared, new Vector3(10.4f, 1.2f, 3.9f), new Vector3(10.5f, 1.2f, 3.8f)]
        );

        Result<Model> left = sections.Generate(hill, "Hill", "10/0_0");
        Result<Model> right = sections.Generate(hill, "Hill", "10/1_0");

        Assert.Equal(GetDrawn(left, 2) - new Vector3(10, 0, 0), GetDrawn(right, 0));
    }

    [Fact]
    public void ASectionHasAMeshForEachQuarterThatHoldsATriangle()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill(
            new Vector3(1, 0, 1),
            new Vector3(5, 0, 5),
            new Vector3(9, 0, 1),
            new Vector3(1, 0, 9),
            new Vector3(9, 0, 9)
        );

        Result<Model> section = sections.Generate(hill, "Hill", "16/0_0");

        Assert.Equal([2, 1, 1, 1], GetTriangleCounts(section));
    }

    [Fact]
    public void AQuarterWithTooManyTrianglesSplitsIntoItsTiles()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = CreateHill([.. Enumerable.Repeat(new Vector3(1, 0, 1), TrianglesPerNode), new Vector3(5, 0, 5)]);

        Result<Model> section = sections.Generate(hill, "Hill", "16/0_0");

        Assert.Equal([TrianglesPerNode, 1], GetTriangleCounts(section));
    }

    [Fact]
    public void AMeshOfASectionKeepsTheMaterialSlotOfItsMesh()
    {
        using TestRun run = new();
        Sections sections = new(run.Get<Log>());
        Model hill = new() { Meshes = [CreateMesh(3, new Vector3(2, 0, 2)), CreateMesh(5, new Vector3(2, 0, 2))] };

        Result<Model> section = sections.Generate(hill, "Hill", "10/0_0");

        Assert.Equal([3, 5], (section.Value?.Meshes ?? []).Select(mesh => mesh.MaterialSlot));
    }

    [Fact]
    public void ASectionOfOneMeshWarnsThatItsBorderIsNotKept()
    {
        using TestRun run = new();
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);
        Sections sections = new(run.Get<Log>());

        sections.Generate(CreateHill(new Vector3(2, 0, 2)), "Hill", "10/0_0");

        Assert.Contains(lines.Messages, line => line.Contains("10/0_0 is one mesh", StringComparison.Ordinal));
    }

    private static Model CreateHill(params Vector3[] centers) => new() { Meshes = [CreateMesh(0, centers)] };

    // A mesh of one triangle around each of the centers.
    private static Mesh CreateMesh(int slot, params Vector3[] centers) =>
        CreateMesh(
            slot,
            [
                .. centers.Select(center =>
                    new[]
                    {
                        center + new Vector3(-0.5f, 0, -0.5f),
                        center + new Vector3(0, 0, 1),
                        center + new Vector3(0.5f, 0, -0.5f),
                    }
                ),
            ]
        );

    private static Model CreateModel(params Vector3[][] triangles) => new() { Meshes = [CreateMesh(0, triangles)] };

    private static Mesh CreateMesh(int slot, Vector3[][] triangles)
    {
        Vertex[] vertices =
        [
            .. triangles
                .SelectMany(static corners => corners)
                .Select(static corner => new Vertex { Position = corner }),
        ];

        return new Mesh
        {
            Vertices = vertices,
            Indices = Enumerable.Range(0, vertices.Length).Select(static index => (uint)index).ToArray(),
            MaterialSlot = slot,
        };
    }

    // The center of each triangle of a section, whose corners are on the grid of these tests.
    private static ImmutableArray<Vector3> GetCenters(Result<Model> section)
    {
        ImmutableArray<Vector3>.Builder centers = ImmutableArray.CreateBuilder<Vector3>();
        foreach (Mesh mesh in section.Value?.Meshes ?? [])
        {
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                Vector3 sum = GetPosition(mesh, i) + GetPosition(mesh, i + 1) + GetPosition(mesh, i + 2);
                centers.Add(sum / 3);
            }
        }

        return centers.ToImmutable();
    }

    private static IEnumerable<int> GetTriangleCounts(Result<Model> section) =>
        (section.Value?.Meshes ?? []).Select(static mesh => mesh.Indices.Length / 3);

    // Where the renderer draws a corner of the first triangle of a section: on the grid of its mesh.
    private static Vector3 GetDrawn(Result<Model> section, int corner)
    {
        Mesh mesh = section.Value?.Meshes[0] ?? throw new InvalidOperationException(section.Error);
        Vector3 low = new(float.MaxValue);
        Vector3 high = new(float.MinValue);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            low = Vector3.Min(low, mesh.Vertices.Span[i].Position);
            high = Vector3.Max(high, mesh.Vertices.Span[i].Position);
        }

        Vector3 extent = (high - low) / 2;
        Vector3 reach = Vector3.Max(Vector3.Abs(low), Vector3.Abs(high));
        float step = Mesh.GetPositionStep(
            MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)),
            MathF.Max(reach.X, MathF.Max(reach.Y, reach.Z))
        );
        Vector3 position = GetPosition(mesh, corner);

        return new Vector3(
            MathF.Round(position.X / step) * step,
            MathF.Round(position.Y / step) * step,
            MathF.Round(position.Z / step) * step
        );
    }

    private static Vector3 GetPosition(Mesh mesh, int index) =>
        mesh.Vertices.Span[(int)mesh.Indices.Span[index]].Position;
}
