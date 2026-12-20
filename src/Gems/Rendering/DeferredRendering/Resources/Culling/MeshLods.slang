// The levels of detail of each mesh, which a levels-of-detail gem writes (MeshLods in MeshLods.cs) and the culling
// reads.
module "DeferredRendering/Culling/MeshLods";
import Magic.Core.Heap;

// The most levels a mesh has, as GpuWorld.MaxLevels in GpuWorld.cs of Core.
public static const uint MAX_LEVELS = 8u;

// The twin of GpuMeshLod in GpuMeshLod.cs: one level of detail of a mesh, its part of the world's index buffer and its
// error in the mesh's own metres. A mesh has MAX_LEVELS rows. Level 0 is the mesh itself, and each level after it is
// coarser. A mesh with no levels has zero rows.
public struct GpuMeshLod
{
    public uint first_index;
    public uint index_count;
    public float error;
    // How many levels the mesh has, in the row of its level 0; 0 in its other rows.
    public uint level_count;
}

// One level of a mesh.
public GpuMeshLod LoadLod(ArrayRef<GpuMeshLod> lods, uint mesh, uint level)
{
    return lods[mesh * MAX_LEVELS + level];
}

// How many levels a mesh has; 0 while they are not on the GPU.
public uint LoadLodCount(ArrayRef<GpuMeshLod> lods, uint mesh) { return LoadLod(lods, mesh, 0u).level_count; }
