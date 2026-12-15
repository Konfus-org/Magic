using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Resources;

/// <summary>
/// The twin of <c>GpuMaterialProperties</c> in <c>Surface/MaterialSurface.slang</c>: the alpha mode, the cutoff
/// and the transmission of a material asset.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuMaterialProperties
{
    public uint AlphaMode;
    public float AlphaCutoff;

    /// <summary>
    /// Below 0: one less the surface's alpha.
    /// </summary>
    public float SpecularTransmission;

    public float DiffuseTransmission;
    public float Thickness;
    public float Ior;
    public float AttenuationDistance;
    public uint Pad;
    public Vector4 AttenuationColor;
}
