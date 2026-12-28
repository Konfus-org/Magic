using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>WriteSurfaceVolumesConstants</c> in <c>PostProcessing/SurfaceVolumes.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSurfaceVolumesConstants
{
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuBuffer Layers;
    public GpuPointEffects SkyEffects;
    public GpuPointEffects AmbianceEffects;
    public ImageRef EnvironmentVisibility;
    public ImageRef AmbientLight;
    public ImageRef AmbientFloor;
    public GpuAmbiance WorldAmbiance;
    public float WorldIlluminance;
}
