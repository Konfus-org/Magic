using Magic.Graphics.Api;

namespace Magic.Bridge;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class BridgeResources
{
    public static readonly ResourceHandle<GpuBuffer> Constants = new("Bridge constants");

    public static readonly ResourceHandle<GpuTexture> Copy = new("Bridge copy");

    public static readonly ResourceHandle<GpuBuffer> Readback = new("Bridge readback");
}
