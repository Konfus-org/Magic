using Magic.Graphics.Api;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The levels of detail of the world's meshes, which a level of detail gem makes once a frame from the
/// <see cref="GpuWorld"/>: for each mesh, its levels, coarser and coarser.
/// </summary>
/// <remarks>
/// <see cref="Levels"/> holds <see cref="GpuWorld.MaxLevels"/> rows of <see cref="GpuMeshLevel"/> for each mesh of the
/// world, by the mesh's index: for each level its first index and index count in <see cref="GpuWorld.Indices"/> and
/// its error in the mesh's own metres. Level 0 is the mesh itself, and its row holds the mesh's count of levels. The
/// indices of the other levels are the mesh's extra indices, after its own. A mesh with no levels has zero rows, and
/// draws itself.
/// </remarks>
/// <param name="Levels">The <see cref="GpuMeshLevel"/> rows, by mesh and level.</param>
public readonly record struct MeshLevels(GpuBuffer Levels);
