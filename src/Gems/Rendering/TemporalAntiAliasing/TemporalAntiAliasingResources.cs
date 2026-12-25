using Magic.Graphics.Api;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class TemporalAntiAliasingResources
{
    public static readonly ResourceHandle<GpuBuffer> ResolveTaaConstants = new("Resolve TAA constants");

    public static readonly ResourceHandle<GpuTexture> TaaOutput = new("TAA output");

    public static readonly ResourceHandle<GpuTexture> TaaHistory = new("TAA history");
}
