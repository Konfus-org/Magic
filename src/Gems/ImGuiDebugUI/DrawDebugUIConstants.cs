using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// The twin of <c>DrawDebugUIConstants</c> in <c>ImGuiDebugUI/DrawDebugUI.slang</c>: what the shaders of the debug UI
/// read.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct DrawDebugUIConstants
{
    /// <summary>
    /// One over the width and the height of the window's image, in pixels.
    /// </summary>
    public Vector2 InverseSize;

    /// <summary>
    /// The vertices of the frame, as ImGui's <c>ImDrawVert</c> rows.
    /// </summary>
    public GpuBuffer Vertices;

    public GpuSampler Sampler;
}
