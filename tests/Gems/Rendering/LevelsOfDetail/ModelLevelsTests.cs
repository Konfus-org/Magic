using System.Collections.Immutable;
using System.Numerics;
using Magic.Graphics.Gpu;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.LevelsOfDetail.Tests;

/// <summary>
/// The levels of a model by its meshes, and the vertices and indices that they add to the world.
/// </summary>
/// <remarks>
/// The levels of the tests are for two meshes: the first has none, and the second has two levels and one more vertex.
/// </remarks>
public sealed class ModelLevelsTests
{
    [Fact]
    public void TheLevelsOfAMeshSpanTheirIndices()
    {
        ModelLevels levels = Create();

        (int FirstIndex, int IndexCount, int LevelCount) range = levels.GetMeshLevels(1);

        Assert.Equal((0, 9, 2), range);
    }

    [Fact]
    public void AMeshWithNoLevelHasNoIndices()
    {
        ModelLevels levels = Create();

        (int FirstIndex, int IndexCount, int LevelCount) range = levels.GetMeshLevels(0);

        Assert.Equal((0, 0, 0), range);
    }

    [Fact]
    public void ALevelOfAMeshPastTheCountIsForNoMesh()
    {
        ModelLevels levels = new([new(0, 0, 3, 1), new(5, 3, 3, 1)], new uint[6], [], [0]);

        LevelRange[] range = levels.GetLevels(0).ToArray();

        Assert.Equal([new LevelRange(0, 0, 3, 1)], range);
    }

    [Fact]
    public void AnExtraVertexIsACopyOfItsSourceAtItsOwnPlace()
    {
        Model model = CreateModel();

        Result<ImmutableArray<ExtraGeometry>> geometry = Create().CreateExtraGeometry(model);

        Vertex copy = geometry.Value[1].Vertices.Span[0];
        Assert.Equal((new Vector3(7), new Vector2(2, 2)), (copy.Position, copy.Uv));
    }

    [Fact]
    public void LevelsForAnotherCountOfMeshesFail()
    {
        Model model = new() { Meshes = CreateModel().Meshes[..1] };

        Result<ImmutableArray<ExtraGeometry>> geometry = Create().CreateExtraGeometry(model);

        Assert.Equal("they are for 2 meshes, not its 1.", geometry.Error);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void ACopyOfAVertexThatTheMeshDoesNotHaveFails(int source)
    {
        ModelLevels levels = new([], [], [new ExtraVertex(source, Vector3.Zero)], [0, 1]);

        Result<ImmutableArray<ExtraGeometry>> geometry = levels.CreateExtraGeometry(CreateModel());

        Assert.Equal("they copy vertices that the meshes do not have.", geometry.Error);
    }

    [Fact]
    public void LevelsThatReachPastTheirIndicesFail()
    {
        ModelLevels levels = new([new(0, 0, 9, 1)], new uint[6], [], [0, 0]);

        Result<ImmutableArray<ExtraGeometry>> geometry = levels.CreateExtraGeometry(CreateModel());

        Assert.Equal("their levels reach past their indices.", geometry.Error);
    }

    [Fact]
    public void LevelsWhoseIndicesAreNotInOrderFail()
    {
        ModelLevels levels = new([new(0, 3, 3, 0.5f), new(0, 0, 0, 1)], new uint[6], [], [0, 0]);

        Result<ImmutableArray<ExtraGeometry>> geometry = levels.CreateExtraGeometry(CreateModel());

        Assert.Equal("their levels reach past their indices.", geometry.Error);
    }

    private static ModelLevels Create() =>
        new(
            [new(1, 0, 6, 0.5f), new(1, 6, 3, 1)],
            [0, 1, 2, 2, 1, 3, 0, 1, 3],
            [new ExtraVertex(2, new Vector3(7))],
            [0, 1]
        );

    // Two meshes of a triangle, whose vertices have their index as their texture coordinates.
    private static Model CreateModel()
    {
        Mesh mesh = new()
        {
            Vertices = new Vertex[]
            {
                new() { Uv = new Vector2(0) },
                new() { Uv = new Vector2(1) },
                new() { Uv = new Vector2(2) },
            },
            Indices = new uint[] { 0, 1, 2 },
        };

        return new Model { Meshes = [mesh, mesh] };
    }
}
