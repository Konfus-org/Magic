using System.Runtime.InteropServices;

namespace Magic.GpuCulling;

/// <summary>
/// The groups of the late culling's indirect dispatch, which <c>GpuCulling/Cull.slang</c> counts in x: Bevy's
/// <c>LatePreprocessWorkItemIndirectParameters</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct LatePreprocessWorkItemIndirectParameters(
    uint DispatchX,
    uint DispatchY,
    uint DispatchZ
);
