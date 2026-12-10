// The levels of detail of each mesh, which a levels-of-detail gem writes (MeshLods in RenderRecords.cs of Core) and the
// culling reads.
module "Scene/MeshLods";
import Core.Heap;

// One level of detail of a mesh: its part of the levels' index buffer, and its error in the mesh's own metres.
public struct GpuMeshLod
{
    public uint first_index;
    public uint index_count;
    public float error;
    public uint pad;
}

// The most levels a mesh has, as GpuScene.MaxLevels in GpuScene.cs of Core.
public static const uint MAX_LEVELS = 8u;

// The twin of GpuMeshLods in ShadingRows.cs: the row that MeshLods.Levels holds for each mesh. Level 0 is
// the mesh itself, and each level after it is coarser.
public struct GpuMeshLods
{
    public uint level_count;
    public uint pad0;
    public uint pad1;
    public uint pad2;
    public GpuMeshLod levels[MAX_LEVELS];
}

// The functions below read one field of a mesh's row from the table itself. A copy of the row, indexed by a level that
// is known only as the shader runs, makes the compiler keep all its levels in memory for each thread (Shader Standards).

// How many levels a mesh has; 0 while they are not on the GPU.
public uint LoadLodCount(ArrayRef<GpuMeshLods> lods, uint mesh)
{
    BufferRef buffer = { lods.id };
    return buffer.Load<uint>(mesh * sizeof(GpuMeshLods));
}

// One level of a mesh. The levels follow the row's four words.
public GpuMeshLod LoadLod(ArrayRef<GpuMeshLods> lods, uint mesh, uint level)
{
    BufferRef buffer = { lods.id };
    return buffer.Load<GpuMeshLod>(mesh * sizeof(GpuMeshLods) + 16u + level * sizeof(GpuMeshLod));
}
