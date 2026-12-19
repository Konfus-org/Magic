using System.Runtime.InteropServices;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The groups of the late culling's indirect dispatch, which <c>Culling/Cull.slang</c> counts in x: Bevy's
/// <c>LatePreprocessWorkItemIndirectParameters</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct LatePreprocessWorkItemIndirectParameters(
    uint DispatchX,
    uint DispatchY,
    uint DispatchZ
);
