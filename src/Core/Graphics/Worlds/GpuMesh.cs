using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>GpuMesh</c> in <c>World/World.slang</c>.
/// </summary>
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

    /// <summary>
    /// The power of two of the step of the positions along each axis (<see cref="Gpu.PositionGrid.Exponents"/>).
    /// </summary>
    public uint PositionSteps;
}
