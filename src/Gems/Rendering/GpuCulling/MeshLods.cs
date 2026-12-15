using Magic.Graphics.Api;
using Magic.Graphics.Worlds;

namespace Magic.GpuCulling;

/// <summary>
/// The levels of detail of the world's meshes, which a level of detail gem makes once a frame from the
/// <see cref="GpuWorld"/>: for each mesh, its levels in an index buffer of their own, coarser and coarser.
/// </summary>
/// <remarks>
/// <see cref="Levels"/> holds <see cref="GpuWorld.MaxLevels"/> rows of <see cref="GpuMeshLod"/> for each mesh of the
/// world, by the mesh's index: for each level its first index and index count in <see cref="Indices"/> and its error
/// in the mesh's own metres. Level 0 is the mesh itself, and its row holds the mesh's count of levels. The indices are
/// into the world's vertex pool, with each mesh's vertex offset.
/// </remarks>
/// <param name="Levels">The <see cref="GpuMeshLod"/> rows, by mesh and level.</param>
/// <param name="Indices">The 32-bit indices of every level of every mesh.</param>
public readonly record struct MeshLods(GpuBuffer Levels, GpuBuffer Indices);
