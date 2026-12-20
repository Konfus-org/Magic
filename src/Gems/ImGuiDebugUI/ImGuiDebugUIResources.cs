using Magic.Graphics.Api;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class ImGuiDebugUIResources
{
    public static readonly ResourceHandle<GpuBuffer> DebugUIConstants = new("Debug UI constants");

    public static readonly ResourceHandle<GpuBuffer> DebugUIIndices = new("Debug UI indices");

    public static readonly ResourceHandle<GpuBuffer> DebugUIVertices = new("Debug UI vertices");
}
