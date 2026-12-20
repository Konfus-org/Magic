using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class PostProcessingResources
{
    public static readonly ResourceHandle<GpuBuffer> AutoExposureConstants = new("Auto exposure constants");

    public static readonly ResourceHandle<GpuTexture> Bloom = new("Bloom");

    public static readonly ResourceHandle<GpuBuffer> BloomConstants = new("Bloom constants");

    public static readonly ResourceHandle<GpuTexture> DisplayPicture = new("Display picture");

    public static readonly ResourceHandle<GpuBuffer> Exposure = new("Exposure");

    public static readonly ResourceHandle<GpuTexture> ExposureCompensation = new("Exposure compensation");

    public static readonly ResourceHandle<GpuBuffer> Histogram = new("Histogram");

    public static readonly ResourceHandle<GpuBuffer> PixelEffectConstants = new("Pixel effect constants");

    public static readonly ResourceHandle<GpuTexture> PixelEffectsB = new("Pixel effects B");

    public static readonly ResourceHandle<GpuBuffer> SurfaceVolumesConstants = new("Surface volumes constants");

    public static readonly ResourceHandle<GpuBuffer> TonemappingConstants = new("Tonemapping constants");

    public static readonly ResourceHandle<GpuBuffer> ViewCameraEffects = new("View camera effects");

    public static readonly ResourceHandle<GpuBuffer> ViewPointEffects = new("View point effects");

    public static readonly ResourceHandle<GpuTexture> TonemappingLut = new("Tonemapping LUT");

    public static readonly ResourceHandle<GpuTexture> PixelEffectsA = new("Pixel effects A");
}
