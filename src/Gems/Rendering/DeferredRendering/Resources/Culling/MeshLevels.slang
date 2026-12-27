// The levels of detail of each mesh, which a levels-of-detail gem writes (MeshLevels in MeshLevels.cs) and the culling
// reads.
module "DeferredRendering/Culling/MeshLevels";
import Magic.Core.Heap;

// The most levels a mesh has, as GpuWorld.MaxLevels in GpuWorld.cs of Core.
public static const uint MAX_LEVELS = 8u;

// The twin of GpuMeshLevel in GpuMeshLevel.cs: one level of detail of a mesh, its part of the world's index buffer and
// its error in the mesh's own metres. A mesh has MAX_LEVELS rows. Level 0 is the mesh itself, and each level after it
// is coarser. A mesh with no levels has zero rows.
public struct GpuMeshLevel
{
    public uint first_index;
    public uint index_count;
    public float error;
    // How many levels the mesh has, in the row of its level 0; 0 in its other rows.
    public uint level_count;
}

// One level of a mesh.
public GpuMeshLevel LoadMeshLevel(ArrayRef<GpuMeshLevel> levels, uint mesh, uint level)
{
    return levels[mesh * MAX_LEVELS + level];
}

// How many levels a mesh has; 0 while they are not on the GPU.
public uint LoadMeshLevelCount(ArrayRef<GpuMeshLevel> levels, uint mesh)
{
    return LoadMeshLevel(levels, mesh, 0u).level_count;
}
