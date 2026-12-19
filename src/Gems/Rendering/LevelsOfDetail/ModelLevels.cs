using System.Collections.Immutable;
using Magic.Media;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The levels of detail of a model's meshes after level 0, as <see cref="LevelsPreprocessor"/> makes them.
/// </summary>
/// <param name="Levels">Each level, by mesh and then from fine to coarse.</param>
/// <param name="Indices">The indices of all the levels, three for each triangle, into the vertices of their mesh and
/// then its extra vertices.</param>
/// <param name="Vertices">The extra vertices of each mesh, one mesh after the other: the grown parts of its pruned
/// levels, each a copy of a vertex of the mesh at a new position.</param>
/// <param name="VertexCounts">How many of <paramref name="Vertices"/> each mesh has, by the mesh's index.</param>
internal sealed record ModelLevels(LevelRange[] Levels, uint[] Indices, ExtraVertex[] Vertices, int[] VertexCounts)
{
    /// <summary>
    /// The extra vertices of each mesh of <paramref name="model"/>, by the mesh's index: each a copy of the vertex of
    /// the mesh that it names, at its own position. Or why they do not fit the model.
    /// </summary>
    public Result<ImmutableArray<ReadOnlyMemory<Vertex>>> CreateExtraVertices(Model model)
    {
        if (VertexCounts.Length != model.Meshes.Length)
            return Result.Failure($"they are for {VertexCounts.Length} meshes, not its {model.Meshes.Length}.");

        ImmutableArray<ReadOnlyMemory<Vertex>>.Builder meshes = ImmutableArray.CreateBuilder<ReadOnlyMemory<Vertex>>(
            VertexCounts.Length
        );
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

            meshes.Add(copies);
            first += copies.Length;
        }

        return Result.Success(meshes.MoveToImmutable());
    }
}
