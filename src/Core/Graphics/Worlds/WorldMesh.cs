using Magic.Media;

namespace Magic.Graphics.Worlds;

/// <summary>
/// A mesh of a <c>GpuWorld</c>: the model it is of, its index in the model, its part of the pools, and the version of
/// its load.
/// </summary>
/// <remarks>
/// An index of the list of meshes that holds no mesh has the version 0. A mesh that loads into an index that another
/// mesh had gets a different version, so what keeps data by the index compares the version and makes its data again.
/// <c>VertexCount</c> counts the mesh's vertices in the pool from <c>VertexOffset</c>, its own and its extra ones.
/// <c>ExtraVertexCount</c> counts the vertices after the mesh's own in the pool, which a gem's
/// <see cref="Resources.IExtraVertices"/> gave.
/// </remarks>
public readonly record struct WorldMesh(
    Handle<Model> Model,
    int Index,
    int FirstIndex,
    int IndexCount,
    int VertexOffset,
    uint Version,
    int VertexCount,
    int ExtraVertexCount
);
