using Magic.Graphics.Api;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class AmbientOcclusionResources
{
    public static readonly ResourceHandle<GpuTexture> AmbientOcclusion = new("Ambient occlusion");

    public static readonly ResourceHandle<GpuBuffer> CacaoConstants = new("CACAO constants");

    public static readonly ResourceHandle<GpuTexture> CacaoDeinterleavedDepths = new("CACAO deinterleaved depths");

    public static readonly ResourceHandle<GpuTexture> CacaoSsaoPing = new("CACAO SSAO ping");

    public static readonly ResourceHandle<GpuTexture> CacaoSsaoPong = new("CACAO SSAO pong");

    public static readonly ResourceHandle<GpuBuffer> WriteSurfaceOcclusionConstants = new(
        "Write surface occlusion constants"
    );
}
