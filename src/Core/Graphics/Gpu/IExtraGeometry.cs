using System.Collections.Immutable;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// Gives the geometry that a gem puts after each mesh of a model on the GPU: vertices after the mesh's own vertices,
/// and indices after the mesh's own indices, which reach them.
/// </summary>
/// <remarks>
/// Core loads them when a model loads, before the model's meshes go into the world's pools. The extra vertices of a
/// mesh follow its own vertices: the first has the index <c>Mesh.Vertices.Length</c>. The extra indices of a mesh
/// follow its own indices, and are into its vertices and then its extra vertices, as its own indices are. The mesh's
/// own indices do not reach the extra vertices, and its own range of indices does not hold the extra indices, so they
/// change nothing that draws the mesh itself. Core bakes the occlusion of the extra vertices as it bakes that of the
/// mesh's own (<see cref="Vertex.Occlusion"/>). <c>WorldMesh.ExtraVertexCount</c> and <c>WorldMesh.ExtraIndexCount</c>
/// tell how many a mesh in the pools has. The extra indices can hold levels of detail of the mesh
/// (<see cref="ExtraGeometry.LevelCount"/>): each draw group of the mesh gets a draw for each
/// (<c>WorldMesh.LevelCount</c>). One gem of a project can give them.
/// </remarks>
public interface IExtraGeometry
{
    /// <summary>
    /// The extra geometry of each mesh of <paramref name="model"/>, by the mesh's index, or why it could not load.
    /// </summary>
    /// <remarks>
    /// It runs on a worker, for several models at the same time. <paramref name="loaded"/> is the model that
    /// <paramref name="model"/> loaded. A model whose extra geometry failed goes on the GPU with its own geometry
    /// alone.
    /// </remarks>
    Task<Result<ImmutableArray<ExtraGeometry>>> LoadExtraGeometryAsync(
        AssetHandle<Model> model,
        Model loaded,
        CancellationToken cancel
    );
}
