using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

// The twin of GpuMesh in World/World.slang.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuMesh
{
    public uint FirstIndex;
    public uint IndexCount;
    public int VertexOffset;
    public uint VertexCount;
    public Vector3 AabbCenter;
    public float BoundingRadius;
    public Vector3 AabbHalfExtents;

    // The power of two of the step of the positions along each axis (Gpu.PositionPacking.Exponents).
    public uint PositionSteps;
}
