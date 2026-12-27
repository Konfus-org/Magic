using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class DeferredRenderingResources
{
    public static readonly ResourceHandle<GpuTexture> Albedo = new("Albedo");

    public static readonly ResourceHandle<GpuTexture> AreaLightLuts = new("Area light LUTs");

    public static readonly ResourceHandle<GpuBuffer> CasterViewMatrices = new("Caster view matrices");

    public static readonly ResourceHandle<GpuBuffer> ClusterIndices = new("Cluster indices");

    public static readonly ResourceHandle<GpuBuffer> ClusterOffsetsAndCounts = new("Cluster offsets and counts");

    public static readonly ResourceHandle<GpuBuffer> CullConstants = new("Cull constants");

    public static readonly ResourceHandle<GpuTexture> DepthPyramid = new("Depth pyramid");

    public static readonly ResourceHandle<GpuBuffer> DrawArguments = new("Draw arguments");

    public static readonly ResourceHandle<GpuBuffer> DrawCounts = new("Draw counts");

    public static readonly ResourceHandle<GpuBuffer> DrawKeyBases = new("Draw key bases");

    public static readonly ResourceHandle<GpuBuffer> DrawKeyCounts = new("Draw key counts");

    public static readonly ResourceHandle<GpuTexture> Emissive = new("Emissive");

    public static readonly ResourceHandle<GpuTexture> Final = new("Final");

    public static readonly ResourceHandle<GpuBuffer> GpuLights = new("GPU lights");

    public static readonly ResourceHandle<GpuBuffer> InstanceSlots = new("Instance slots");

    public static readonly ResourceHandle<GpuBuffer> KeptInstances = new("Kept instances");

    public static readonly ResourceHandle<GpuBuffer> LateDispatch = new("Late dispatch");

    public static readonly ResourceHandle<GpuBuffer> LateWorkItems = new("Late work items");

    public static readonly ResourceHandle<GpuBuffer> LayerConstants = new("Layer constants");

    public static readonly ResourceHandle<GpuBuffer> LightFrustums = new("Light frustums");

    public static readonly ResourceHandle<GpuBuffer> LightModes = new("Light modes");

    public static readonly ResourceHandle<GpuBuffer> LightTexels = new("Light texels");

    public static readonly ResourceHandle<GpuBuffer> Lights = new("Lights");

    public static readonly ResourceHandle<GpuBuffer> MeasureRoomLightConstants = new("Measure room light constants");

    public static readonly ResourceHandle<GpuTexture> Metalness = new("Metalness");

    public static readonly ResourceHandle<GpuTexture> Motion = new("Motion");

    public static readonly ResourceHandle<GpuTexture> Normal = new("Normal");

    public static readonly ResourceHandle<GpuBuffer> PrepassConstants = new("Prepass constants");

    public static readonly ResourceHandle<GpuBuffer> ProxyDrawArguments = new("Proxy draw arguments");

    public static readonly ResourceHandle<GpuBuffer> ProxyDrawCounts = new("Proxy draw counts");

    public static readonly ResourceHandle<GpuBuffer> ReceiverMaskConstants = new("Receiver mask constants");

    public static readonly ResourceHandle<GpuBuffer> ReceiverMasks = new("Receiver masks");

    public static readonly ResourceHandle<GpuTexture> RoomLight = new("Room light");

    public static readonly ResourceHandle<GpuBuffer> ShadingConstants = new("Shading constants");

    public static readonly ResourceHandle<GpuTexture> TransmissionBackground = new("Transmission background");

    public static readonly ResourceHandle<GpuBuffer> TransparencyConstants = new("Transparency constants");

    public static readonly ResourceHandle<GpuBuffer> TransparencyCounters = new("Transparency counters");

    public static readonly ResourceHandle<GpuBuffer> TransparencyHeads = new("Transparency heads");

    public static readonly ResourceHandle<GpuBuffer> TransparencyLayers = new("Transparency layers");

    public static readonly ResourceHandle<GpuBuffer> TransparencyRows = new("Transparency rows");

    public static readonly ResourceHandle<GpuBuffer> TransparencyTileCounts = new("Transparency tile counts");

    public static readonly ResourceHandle<GpuBuffer> TransparencyTiles = new("Transparency tiles");
}
