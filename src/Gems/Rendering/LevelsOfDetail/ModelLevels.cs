using System.Collections.Immutable;
using Magic.Graphics.Gpu;
using Magic.Media;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The levels of detail of a model's meshes after level 0, as <see cref="LevelsGenerator"/> makes them.
/// </summary>
internal sealed record ModelLevels : IAsset<ModelLevels>
{
    public ModelLevels(LevelRange[] levels, uint[] indices, ExtraVertex[] vertices, int[] vertexCounts)
    {
        Levels = levels;
        Indices = indices;
        Vertices = vertices;
        VertexCounts = vertexCounts;
        MeshStarts = CreateMeshStarts(levels, vertexCounts.Length);
    }

    /// <summary>
    /// Each level, by mesh and then from fine to coarse.
    /// </summary>
    public LevelRange[] Levels { get; }

    /// <summary>
    /// The indices of all the levels, three for each triangle, into the vertices of their mesh and then its extra
    /// vertices.
    /// </summary>
    /// <remarks>
    /// The indices of a mesh's levels are in a row, and go after the mesh's own indices on the GPU.
    /// </remarks>
    public uint[] Indices { get; }

    /// <summary>
    /// The extra vertices of each mesh, one mesh after the other.
    /// </summary>
    /// <remarks>
    /// They are the grown parts of its pruned levels, each a copy of a vertex of the mesh at a new position.
    /// </remarks>
    public ExtraVertex[] Vertices { get; }

    /// <summary>
    /// How many of <see cref="Vertices"/> each mesh has, by the mesh's index.
    /// </summary>
    public int[] VertexCounts { get; }

    /// <summary>
    /// The index in <see cref="Levels"/> of the first level of each mesh, by the mesh's index, and the count of the
    /// levels at the end.
    /// </summary>
    /// <remarks>
    /// The levels of a mesh are in a row, so a mesh finds them without a walk over each level.
    /// </remarks>
    public int[] MeshStarts { get; }

    /// <summary>
    /// Creates the extra geometry of each mesh of <paramref name="model"/>, by the mesh's index.
    /// </summary>
    /// <returns>
    /// The extra vertices of each mesh, each a copy of the vertex of the mesh that it names at its own position, and
    /// the indices of its levels. Or why they do not fit the model.
    /// </returns>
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
                if (extra.Source < 0 || extra.Source >= own.Length)
                    return Result.Failure("they copy vertices that the meshes do not have.");

                copies[i] = own[extra.Source] with { Position = extra.Position };
            }

            (int firstIndex, int indexCount, int levels) = GetMeshLevels(mesh);
            if (indexCount < 0 || firstIndex + indexCount > Indices.Length)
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
        Levels.AsSpan(MeshStarts[mesh], MeshStarts[mesh + 1] - MeshStarts[mesh]);

    /// <summary>
    /// The levels of <paramref name="mesh"/>: the range of <see cref="Indices"/> that holds them, and how many there
    /// are.
    /// </summary>
    /// <remarks>
    /// The levels of a mesh are in a row, and so are their indices.
    /// </remarks>
    /// <returns>The range and the count, all 0 for a mesh with no level.</returns>
    public (int FirstIndex, int IndexCount, int LevelCount) GetMeshLevels(int mesh)
    {
        ReadOnlySpan<LevelRange> levels = GetLevels(mesh);
        if (levels.IsEmpty)
            return (0, 0, 0);

        int first = levels[0].FirstIndex;

        return (first, levels[^1].FirstIndex + levels[^1].IndexCount - first, levels.Length);
    }

    // The first level of each of meshCount meshes in levels, which are by mesh,
    // and the count of the levels at the end. A level of a mesh past the count is for no mesh.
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
