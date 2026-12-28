using Magic.Graphics.Api;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class TemporalAntiAliasingResources
{
    public static readonly ResourceHandle<GpuTexture> History = new("TAA history");

    public static readonly ResourceHandle<GpuTexture> Output = new("TAA output");

    public static readonly ResourceHandle<GpuBuffer> ResolveTaaConstants = new("Resolve TAA constants");
}
