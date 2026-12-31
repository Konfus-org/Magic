using Magic.Graphics.Api;

namespace Magic.Graphics;

/// <summary>
/// The textures and buffers that Core's own steps make.
/// </summary>
internal static class CoreResources
{
    /// <summary>
    /// The row of each view, as <c>View/View.slang</c>'s <c>GpuView</c>.
    /// </summary>
    public static readonly ResourceHandle<GpuBuffer> GpuView = new("GPU view");

    public static readonly ResourceHandle<GpuBuffer> WorldConstants = new("World constants");

    public static readonly ResourceHandle<GpuBuffer> EncodeOutputConstants = new("Encode output constants");

    public static readonly ResourceHandle<GpuBuffer> DrawCoverConstants = new("Draw cover constants");

    public static readonly ResourceHandle<GpuBuffer> BakeOcclusionConstants = new("Bake occlusion constants");

    public static readonly ResourceHandle<GpuBuffer> OcclusionBakeView = new("Occlusion bake view");

    public static readonly ResourceHandle<GpuBuffer> Instances = new("Instances");

    public static readonly ResourceHandle<GpuBuffer> Batches = new("Batches");

    public static readonly ResourceHandle<GpuBuffer> Draws = new("Draws");

    public static readonly ResourceHandle<GpuBuffer> FailureTable = new("Failure table");

    public static readonly ResourceHandle<GpuBuffer> ImageTable = new("Image table");

    public static readonly ResourceHandle<GpuBuffer> Materials = new("Materials");

    public static readonly ResourceHandle<GpuBuffer> WorldIndices = new("World indices");

    public static readonly ResourceHandle<GpuBuffer> WorldMeshes = new("World meshes");

    public static readonly ResourceHandle<GpuBuffer> WorldVertices = new("World vertices");

    public static readonly ResourceHandle<GpuBuffer> FailureBanner = new("Failure banner");

    public static readonly ResourceHandle<GpuBuffer> Screenshot = new("Screenshot");

    public static readonly ResourceHandle<GpuBuffer> HdrScreenshot = new("HDR screenshot");

    public static readonly ResourceHandle<GpuTexture> Depth = new("Depth");

    public static readonly ResourceHandle<GpuTexture> OcclusionBakeDepth = new("Occlusion bake depth");

    public static readonly ResourceHandle<GpuTexture> Output = new("Output");

    public static readonly ResourceHandle<GpuTexture> ComposedWindow = new("Composed window");

    public static readonly ResourceHandle<GpuTexture> HdrWindow = new("HDR window");

    public static readonly ResourceHandle<GpuTexture> HeldWindow = new("Held window");
}
