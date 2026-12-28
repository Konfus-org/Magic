using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class CascadedShadowsResources
{
    public static readonly ResourceHandle<GpuBuffer> CascadeConstants = new("Cascade constants");

    public static readonly ResourceHandle<GpuBuffer> CascadePartitionBounds = new("Cascade partition bounds");

    public static readonly ResourceHandle<GpuBuffer> FittedCascades = new("Fitted cascades");

    public static readonly ResourceHandle<GpuBuffer> KeptSunFits = new("Kept sun fits");

    public static readonly ResourceHandle<GpuBuffer> KeptSunMapClears = new("Kept sun map clears");

    public static readonly ResourceHandle<GpuTexture> ScreenSpaceShadow = new("Screen-space shadow");

    public static readonly ResourceHandle<GpuBuffer> SetupCascadesConstants = new("Setup cascades constants");

    public static readonly ResourceHandle<GpuBuffer> SunViewFits = new("Sun view fits");

    public static readonly ResourceHandle<GpuBuffer> SunViews = new("Sun views");

    public static readonly ResourceHandle<GpuBuffer> WriteScreenSpaceShadowConstants = new(
        "Write screen-space shadow constants"
    );

    public static readonly ResourceHandle<GpuBuffer> WriteSunShadowsConstants = new("Write sun shadows constants");
}
