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
/// <c>IndexCount</c> counts the mesh's own indices from <c>FirstIndex</c>. <c>ExtraVertexCount</c> and
/// <c>ExtraIndexCount</c> count the vertices and the indices after the mesh's own in the pools, which a gem's
/// <see cref="Resources.IExtraGeometry"/> gave. <c>LevelCount</c> counts the levels of detail that the mesh draws at:
/// its own indices, then each level that the extra indices hold. Each draw group of the mesh has a draw for each.
/// </remarks>
public readonly record struct WorldMesh(
    Handle<Model> Model,
    int Index,
    int FirstIndex,
    int IndexCount,
    int VertexOffset,
    uint Version,
    int VertexCount,
    int ExtraVertexCount,
    int ExtraIndexCount,
    int LevelCount
);
