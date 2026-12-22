using System.Collections.Immutable;
using Magic.Graphics.Gpu;
using Magic.Media;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The levels of detail of a model's meshes after level 0, as <see cref="LevelsGenerator"/> makes them.
/// </summary>
/// <param name="Levels">Each level, by mesh and then from fine to coarse.</param>
/// <param name="Indices">The indices of all the levels, three for each triangle, into the vertices of their mesh and
/// then its extra vertices. The indices of a mesh's levels are in a row, and go after the mesh's own indices on the
/// GPU.</param>
/// <param name="Vertices">The extra vertices of each mesh, one mesh after the other: the grown parts of its pruned
/// levels, each a copy of a vertex of the mesh at a new position.</param>
/// <param name="VertexCounts">How many of <paramref name="Vertices"/> each mesh has, by the mesh's index.</param>
internal sealed record ModelLevels(LevelRange[] Levels, uint[] Indices, ExtraVertex[] Vertices, int[] VertexCounts)
    : IAsset<ModelLevels>
{
    /// <summary>
    /// The index in <see cref="Levels"/> of the first level of each mesh, by the mesh's index, and the count of the
    /// levels at the end: the levels of a mesh are in a row, so a mesh finds them without a walk over each level.
    /// </summary>
    private readonly int[] _meshStarts = CreateMeshStarts(Levels, VertexCounts.Length);

    /// <summary>
    /// The extra geometry of each mesh of <paramref name="model"/>, by the mesh's index: its extra vertices, each a copy
    /// of the vertex of the mesh that it names at its own position, and the indices of its levels. Or why they do not
    /// fit the model.
    /// </summary>
    public Result<ImmutableArray<ExtraGeometry>> CreateExtraGeometry(Model model)
    {
        if (VertexCounts.Length != model.Meshes.Length)
            return Result.Failure($"they are for {VertexCounts.Length} meshes, not its {model.Meshes.Length}.");

        ImmutableArray<ExtraGeometry>.Builder meshes = ImmutableArray.CreateBuilder<ExtraGeometry>(VertexCounts.Length);
        int first = 0;
        for (int mesh = 0; mesh < VertexCounts.Length; mesh++)
        {
            ReadOnlySpan<Vertex> own = model.Meshes[mesh].Vertices.Span;
            Vertex[] copies = new Vertex[VertexCounts[mesh]];
            for (int i = 0; i < copies.Length; i++)
            {
                ExtraVertex extra = Vertices[first + i];
                if ((uint)extra.Source >= (uint)own.Length)
                    return Result.Failure("they copy vertices that the meshes do not have.");

                copies[i] = own[extra.Source] with { Position = extra.Position };
            }

            (int firstIndex, int indexCount, int levels) = GetMeshLevels(mesh);
            if (firstIndex + indexCount > Indices.Length)
                return Result.Failure("their levels reach past their indices.");

            meshes.Add(new ExtraGeometry(copies, Indices.AsMemory(firstIndex, indexCount), levels));
            first += copies.Length;
        }

        return Result.Success(meshes.MoveToImmutable());
    }

    /// <summary>
    /// The levels of <paramref name="mesh"/>, from fine to coarse.
    /// </summary>
    public ReadOnlySpan<LevelRange> GetLevels(int mesh) =>
        Levels.AsSpan(_meshStarts[mesh], _meshStarts[mesh + 1] - _meshStarts[mesh]);

    /// <summary>
    /// The levels of <paramref name="mesh"/>: the range of <see cref="Indices"/> that holds them, and how many there
    /// are. The levels of a mesh are in a row, and so are their indices. All 0 for a mesh with no level.
    /// </summary>
    public (int FirstIndex, int IndexCount, int LevelCount) GetMeshLevels(int mesh)
    {
        ReadOnlySpan<LevelRange> levels = GetLevels(mesh);
        if (levels.IsEmpty)
            return (0, 0, 0);

        int first = levels[0].FirstIndex;

        return (first, levels[^1].FirstIndex + levels[^1].IndexCount - first, levels.Length);
    }

    /// <summary>
    /// The first level of each of <paramref name="meshCount"/> meshes in <paramref name="levels"/>, which are by mesh,
    /// and the count of the levels at the end. A level of a mesh past the count is for no mesh.
    /// </summary>
    private static int[] CreateMeshStarts(LevelRange[] levels, int meshCount)
    {
        int[] starts = new int[meshCount + 1];
        foreach (LevelRange level in levels)
        {
            if ((uint)level.Mesh < (uint)meshCount)
                starts[level.Mesh + 1]++;
        }

        for (int mesh = 0; mesh < meshCount; mesh++)
        {
            starts[mesh + 1] += starts[mesh];
        }

        return starts;
    }
}
