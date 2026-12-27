using Magic.Media;

namespace Magic.Graphics.Worlds;

/// <summary>
/// A mesh of a <c>GpuWorld</c>: the model it is of, its index in the model, its part of the pools, and the version of
/// its load and its look.
/// </summary>
/// <remarks>
/// An index of the list of meshes that holds no mesh has the version 0. A mesh that loads into an index that another
/// mesh had gets a different version, so what keeps data by the index compares the version and makes its data again.
/// All the meshes of a model also get one new version when the file of a material that draws them, of its shader or of
/// one of its textures changed, as a picture that a gem keeps of the mesh is then old.
/// <c>VertexCount</c> counts the mesh's vertices in the pool from <c>VertexOffset</c>, its own and its extra ones.
/// <c>IndexCount</c> counts the mesh's own indices from <c>FirstIndex</c>. <c>ExtraVertexCount</c> and
/// <c>ExtraIndexCount</c> count the vertices and the indices after the mesh's own in the pools, which a gem's
/// <see cref="Gpu.IExtraGeometry"/> gave. <c>LevelCount</c> counts the levels of detail that the mesh draws at:
/// its own indices, then each level that the extra indices hold. Each draw group of the mesh has a draw for each.
/// </remarks>
public readonly record struct WorldMesh(
    AssetHandle<Model> Model,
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
