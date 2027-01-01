using Magic.Graphics.Api;

namespace Magic.ProceduralSky;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class SkyResources
{
    public static readonly ResourceHandle<GpuBuffer> SkyConstants = new("Sky constants");

    public static readonly ResourceHandle<GpuBuffer> SkyCubeConstants = new("Sky cube constants");
}
