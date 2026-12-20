using Magic.Graphics.Api;

namespace Magic.SkyOcclusion;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class SkyOcclusionResources
{
    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionBlurConstants = new("Sky occlusion blur constants");

    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionConstants = new("Sky occlusion constants");

    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionDrawConstants = new("Sky occlusion draw constants");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionHorizonsLast = new("Sky occlusion horizons last");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionRawSolidHeights = new(
        "Sky occlusion raw solid heights"
    );

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionScreenVisibility = new(
        "Sky occlusion screen visibility"
    );

    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionSolidBlurConstants = new(
        "Sky occlusion solid blur constants"
    );

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionSolidDepth = new("Sky occlusion solid depth");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionSolidHeights = new("Sky occlusion solid heights");

    public static readonly ResourceHandle<GpuBuffer> SkyOcclusionView = new("Sky occlusion view");

    public static readonly ResourceHandle<GpuBuffer> SkyVisibilityConstants = new("Sky visibility constants");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionHeightsAcross = new("Sky occlusion heights across");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionHeights = new("Sky occlusion heights");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionHorizonsFirst = new("Sky occlusion horizons first");

    public static readonly ResourceHandle<GpuTexture> SkyOcclusionDepth = new("Sky occlusion depth");
}
