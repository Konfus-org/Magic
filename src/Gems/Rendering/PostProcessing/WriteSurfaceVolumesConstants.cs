using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Graph;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>WriteSurfaceVolumesConstants</c> in <c>PostProcessing/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSurfaceVolumesConstants
{
    public uint View;
    public uint Depth;
    public uint Layers;
    public GpuPointEffects SkyEffects;
    public GpuPointEffects AmbianceEffects;
    public ImageRef EnvironmentVisibility;
    public ImageRef AmbientLight;
    public ImageRef AmbientFloor;
    public GpuAmbiance WorldAmbiance;
    public float WorldIlluminance;
}
