using Magic.Graphics.Api;

namespace Magic.ProbeReflections;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class ProbeReflectionsResources
{
    public static readonly ResourceHandle<GpuBuffer> ProbeFaceConstants = new("Probe face constants");

    public static readonly ResourceHandle<GpuTexture> ProbeFaces = new("Probe faces");

    public static readonly ResourceHandle<GpuBuffer> ReflectionProbes = new("Reflection probes");
}
