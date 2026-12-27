using System.Buffers;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.LevelsOfDetail.Tests;

/// <summary>
/// The levels of detail that the generator makes from a model, and the bytes that the cache keeps of them.
/// </summary>
public sealed class LevelsGeneratorTests
{
    // Where the counts of the cached bytes are: the levels, the indices, the extra vertices and the meshes.
    private const int LevelCountOffset = 0;

    private const int HeaderBytes = 16;

    [Fact]
    public void EachLevelHasAtMostHalfTheTrianglesOfTheOneBefore()
    {
        Model model = Grids.Create(meshes: 1);

        ModelLevels levels = Generate(model);

        int[] counts = [model.Meshes[0].Indices.Length, .. levels.Levels.Select(static level => level.IndexCount)];
        Assert.True(counts.Length > 2);
        Assert.All(counts.Zip(counts[1..]), static pair => Assert.InRange(pair.Second, 1, pair.First / 2));
    }

    [Fact]
    public void TheErrorGrowsWithEachLevel()
    {
        ModelLevels levels = Generate(Grids.Create(meshes: 1));

        float[] errors = [0, .. levels.Levels.Select(static level => level.Error)];
        Assert.All(errors.Zip(errors[1..]), static pair => Assert.True(pair.Second > pair.First));
    }

    [Fact]
    public void AMeshThatSharesAnEdgeWithAnotherKeepsItInEachLevel()
    {
        Model model = Grids.Create(meshes: 2);

        ModelLevels levels = Generate(model);

        // The 17 vertices where X is 16 are the shared edge.
        LevelRange[] made = levels.GetLevels(0).ToArray();
        Assert.NotEmpty(made);
        Assert.All(made, level => Assert.Equal(17, CountOnEdge(model.Meshes[0], levels, level)));
    }

    [Fact]
    public void AMeshThatStandsAloneSimplifiesItsEdge()
    {
        Model model = Grids.Create(meshes: 2, gap: 1);

        ModelLevels levels = Generate(model);

        Assert.InRange(CountOnEdge(model.Meshes[0], levels, levels.GetLevels(0)[^1]), 0, 16);
    }

    [Fact]
    public void AMeshOfManySmallPartsKeepsHalfOfThemInEachLevel()
    {
        ModelLevels levels = Generate(Grids.CreateLeaves(count: 320));

        Assert.Equal([160 * 3, 80 * 3, 40 * 3, 20 * 3], levels.Levels.Select(static level => level.IndexCount));
    }

    [Fact]
    public void ThePartsThatStayGrowToCoverTheAreaOfAll()
    {
        Model model = Grids.CreateLeaves(count: 320);

        ModelLevels levels = Generate(model);

        // Each of the 320 parts has an area of a half.
        Assert.All(levels.Levels, level => Assert.Equal(160, GetArea(model.Meshes[0], levels, level), tolerance: 0.1f));
    }

    [Fact]
    public void AMeshOfFewSmallPartsLosesNone()
    {
        ModelLevels levels = Generate(Grids.CreateLeaves(count: 255));

        Assert.Empty(levels.Vertices);
    }

    [Fact]
    public void TheSameModelGivesTheSameLevels()
    {
        byte[] first = Write(Generate(Grids.CreateLeaves(count: 320)));

        byte[] second = Write(Generate(Grids.CreateLeaves(count: 320)));

        Assert.Equal(first, second);
    }

    [Fact]
    public void TheLevelsComeBackFromTheirBytes()
    {
        ModelLevels levels = CreateLevels();

        Result<ModelLevels> read = Read(Write(levels));

        Assert.Equal(levels.Levels, read.Value?.Levels);
        Assert.Equal(levels.Indices, read.Value?.Indices);
        Assert.Equal(levels.Vertices, read.Value?.Vertices);
        Assert.Equal(levels.VertexCounts, read.Value?.VertexCounts);
    }

    [Theory]
    [InlineData(HeaderBytes - 1)]
    [InlineData(HeaderBytes)]
    [InlineData(HeaderBytes + 20)]
    public void BytesThatAreCutShortFail(int length)
    {
        byte[] bytes = Write(CreateLevels())[..length];

        Result<ModelLevels> read = Read(bytes);

        Assert.Equal("the entry is cut short.", read.Error);
    }

    [Fact]
    public void ACountUnderZeroFails()
    {
        byte[] bytes = Write(CreateLevels());
        MemoryMarshal.Write(bytes.AsSpan(LevelCountOffset), -1);

        Result<ModelLevels> read = Read(bytes);

        Assert.Equal("the entry is cut short.", read.Error);
    }

    [Fact]
    public void AMeshWithFewerThanNoVerticesFails()
    {
        byte[] bytes = Write(CreateLevels());
        // The counts of the meshes are the last bytes.
        MemoryMarshal.Write(bytes.AsSpan(^sizeof(int)), -1);

        Result<ModelLevels> read = Read(bytes);

        Assert.Equal("a mesh has fewer than no extra vertices.", read.Error);
    }

    [Fact]
    public void VerticesThatNoMeshCountsFail()
    {
        byte[] bytes = Write(CreateLevels());
        MemoryMarshal.Write(bytes.AsSpan(^sizeof(int)), 0);

        Result<ModelLevels> read = Read(bytes);

        Assert.Contains("the extra vertices of the meshes are not the vertices", read.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, 3)]
    [InlineData(0, -3)]
    [InlineData(1, 3)]
    public void ALevelPastTheIndicesFails(int firstIndex, int indexCount)
    {
        ModelLevels levels = new([new LevelRange(0, firstIndex, indexCount, 1)], [0, 1, 2], [], [0]);

        Result<ModelLevels> read = Read(Write(levels));

        Assert.Equal("a level's indices are past the end of the indices.", read.Error);
    }

    [Fact]
    public void ALevelOfAMeshUnderZeroFails()
    {
        byte[] bytes = Write(CreateLevels());
        int start = bytes.AsSpan().IndexOf(MemoryMarshal.AsBytes([new LevelRange(0, 0, 3, 0.5f)]));
        MemoryMarshal.Write(bytes.AsSpan(start), new LevelRange(-1, 0, 3, 0.5f));

        Result<ModelLevels> read = Read(bytes);

        Assert.Equal("a level is for no mesh.", read.Error);
    }

    private static ModelLevels CreateLevels() =>
        new([new LevelRange(0, 0, 3, 0.5f)], [0, 1, 2], [new ExtraVertex(1, new Vector3(1, 2, 3))], [1]);

    private static ModelLevels Generate(Model model)
    {
        using TestRun run = new(Registration.Register);

        return run.Get<LevelsGenerator>().Generate(model, "Hill.glb", "Hill").Value
            ?? throw new InvalidOperationException("The model has no levels.");
    }

    private static Result<ModelLevels> Read(byte[] bytes)
    {
        using TestRun run = new(Registration.Register);

        return run.Get<LevelsGenerator>().Read(bytes);
    }

    private static byte[] Write(ModelLevels levels)
    {
        using TestRun run = new(Registration.Register);
        ArrayBufferWriter<byte> bytes = new();
        run.Get<LevelsGenerator>().Write(levels, bytes);

        return bytes.WrittenSpan.ToArray();
    }

    // How many vertices of a level are on the edge of the first grid, where X is 16.
    private static int CountOnEdge(Mesh mesh, ModelLevels levels, LevelRange level) =>
        levels
            .Indices.AsSpan(level.FirstIndex, level.IndexCount)
            .ToArray()
            .Distinct()
            .Count(index => mesh.Vertices.Span[(int)index].Position.X == 16);

    private static float GetArea(Mesh mesh, ModelLevels levels, LevelRange level)
    {
        float area = 0;
        for (int i = level.FirstIndex; i < level.FirstIndex + level.IndexCount; i += 3)
        {
            Vector3 corner = GetPosition(i);
            area += Vector3.Cross(GetPosition(i + 1) - corner, GetPosition(i + 2) - corner).Length() / 2;
        }

        return area;

        // The extra vertices follow those of the mesh.
        Vector3 GetPosition(int index)
        {
            int vertex = (int)levels.Indices[index];

            return vertex < mesh.Vertices.Length
                ? mesh.Vertices.Span[vertex].Position
                : levels.Vertices[vertex - mesh.Vertices.Length].Position;
        }
    }
}
