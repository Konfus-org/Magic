using Magic.Graphics.Api;

namespace Magic.SkyOcclusion;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class SkyOcclusionResources
{
    public static readonly ResourceHandle<GpuBuffer> BlurHeightsConstants = new("Blur heights constants");

    public static readonly ResourceHandle<GpuBuffer> BlurSolidHeightsConstants = new("Blur solid heights constants");

    public static readonly ResourceHandle<GpuTexture> Depth = new("Sky occlusion depth");

    public static readonly ResourceHandle<GpuBuffer> DrawConstants = new("Sky occlusion draw constants");

    public static readonly ResourceHandle<GpuTexture> Heights = new("Sky occlusion heights");

    public static readonly ResourceHandle<GpuTexture> HeightsAcross = new("Sky occlusion heights across");

    public static readonly ResourceHandle<GpuTexture> HorizonsFirst = new("Sky occlusion horizons first");

    public static readonly ResourceHandle<GpuTexture> HorizonsLast = new("Sky occlusion horizons last");

    public static readonly ResourceHandle<GpuTexture> RawSolidHeights = new("Sky occlusion raw solid heights");

    public static readonly ResourceHandle<GpuTexture> ScreenVisibility = new("Sky occlusion screen visibility");

    public static readonly ResourceHandle<GpuBuffer> ScreenVisibilityConstants = new("Screen visibility constants");

    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionConstants = new("Sky occlusion constants");

    public static readonly ResourceHandle<GpuTexture> SolidDepth = new("Sky occlusion solid depth");

    public static readonly ResourceHandle<GpuTexture> SolidHeights = new("Sky occlusion solid heights");

    public static readonly ResourceHandle<GpuBuffer> View = new("Sky occlusion view");
}
