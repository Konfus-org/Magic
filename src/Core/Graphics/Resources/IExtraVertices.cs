using System.Collections.Immutable;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Resources;

/// <summary>
/// Gives the vertices that a gem puts after the vertices of each mesh of a model on the GPU, where the gem's own
/// indices of the mesh reach them.
/// </summary>
/// <remarks>
/// Core loads them when a model loads, before the model's meshes go into the world's pool of vertices. The extra
/// vertices of a mesh follow its own vertices: the first has the index <c>Mesh.Vertices.Length</c>. The mesh's own
/// indices do not reach them, so they change nothing that draws the mesh itself. Core bakes the occlusion of the extra
/// vertices as it bakes that of the mesh's own (<see cref="Vertex.Occlusion"/>).
/// <c>WorldMesh.ExtraVertexCount</c> tells how many a mesh in the pool has. One gem of a project can give them.
/// </remarks>
public interface IExtraVertices
{
    /// <summary>
    /// The extra vertices of each mesh of <paramref name="model"/>, by the mesh's index, or why they could not load.
    /// </summary>
    /// <remarks>
    /// It runs on a worker, for several models at the same time. <paramref name="loaded"/> is the model that
    /// <paramref name="model"/> loaded. A model whose extra vertices failed goes on the GPU with its own vertices
    /// alone.
    /// </remarks>
    Task<Result<ImmutableArray<ReadOnlyMemory<Vertex>>>> LoadExtraVerticesAsync(
        Handle<Model> model,
        Model loaded,
        CancellationToken cancel
    );
}
