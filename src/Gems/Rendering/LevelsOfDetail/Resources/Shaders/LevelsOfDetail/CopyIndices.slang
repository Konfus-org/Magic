// Copies level 0 of the meshes that came into the world this frame, a range of the world's index pool, into the index
// pool of the levels of detail. Each mesh then has one level until the levels of its model load.
module "LevelsOfDetail/CopyIndices";
import Core.Heap;
import Core.Pass;

// The twin of CopyIndicesConstants in CopyIndicesConstants.cs: the pools of the copy, at the heap id of the pass
// header's x.
public struct CopyIndicesConstants
{
    public ArrayRef<uint> source;
    public BufferRef destination;
}

// The threads in one row of the dispatch. C#'s Renderer.CopyWidth has the same value.
static const uint COPY_WIDTH = 65536u;

// The header's y is the first index that the pass reads, z the first index that it writes, and w the count of indices.
[shader("compute")]
[numthreads(64, 1, 1)]
public void CopyIndices(uint3 thread: SV_DispatchThreadID)
{
    GpuConstants header = GetPassHeader();
    uint index = thread.y * COPY_WIDTH + thread.x;
    if (index >= header.w)
        return;

    CopyIndicesConstants constants = LoadConstants<CopyIndicesConstants>();
    constants.destination.Store<uint>((header.z + index) * 4u, constants.source[header.y + index]);
}
