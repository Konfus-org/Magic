using System.Runtime.InteropServices;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The twin of <c>CopyIndicesConstants</c> in <c>LevelsOfDetail/CopyIndices.slang</c>: the heap ids of the two pools.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CopyIndicesConstants
{
    public uint Source;

    public uint Destination;
}
