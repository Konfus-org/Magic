using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class ShadowMapsResources
{
    public static readonly ResourceHandle<GpuBuffer> ShadowConstants = new("Shadow constants");

    public static readonly ResourceHandle<GpuBuffer> ShadowLights = new("Shadow lights");

    public static readonly ResourceHandle<GpuBuffer> ShadowedLights = new("Shadowed lights");

    public static readonly ResourceHandle<GpuBuffer> WriteSurfaceShadowsConstants = new(
        "Write surface shadows constants"
    );
}
