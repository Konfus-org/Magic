using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Graph;

namespace Magic.AmbientOcclusion;

/// <summary>
/// XeGTAO's <c>GTAOConstants</c> of XeGTAO.h: the twin of <c>GTAOConstants</c> in <c>AmbientOcclusion/XeGTAO.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GTAOConstants
{
    /// <summary>
    /// 1 / the viewport's size.
    /// </summary>
    public Vector2 ViewportPixelSize;

    public Vector2 DepthUnpackConsts;

    public Vector2 NdcToViewMul;

    public Vector2 NdcToViewAdd;

    public Vector2 NdcToViewMulXPixelSize;

    /// <summary>
    /// The world (view space) maximum size of the shadow.
    /// </summary>
    public float EffectRadius;

    public float EffectFalloffRange;

    public float RadiusMultiplier;

    public float FinalValuePower;

    public float DenoiseBlurBeta;

    public float SampleDistributionPower;

    public float DepthMipSamplingOffset;

    /// <summary>
    /// frameIndex % 64 if using TAA or 0 otherwise.
    /// </summary>
    public int NoiseIndex;
}

/// <summary>
/// The twin of <c>GTAOPassConstants</c> in <c>AmbientOcclusion/GTAO.slang</c>: XeGTAO's constants and the heap ids of
/// what its passes read and write.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GTAOPassConstants
{
    public GTAOConstants Consts;

    public uint View;

    public uint SrcRawDepth;

    public uint SrcNormalmap;

    public uint WorkingDepth;

    public uint WorkingAOTerm;

    public uint WorkingEdges;

    public uint SamplerPointClamp;
}

/// <summary>
/// The twin of <c>SurfaceOcclusionConstants</c> in <c>AmbientOcclusion/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceOcclusionConstants
{
    public uint View;
    public uint Depth;
    public uint Layers;
    public uint Occlusion;
    public uint OcclusionDepth;
    public uint OcclusionWidth;
    public uint OcclusionHeight;
    public ImageRef SurfaceOcclusion;
}
