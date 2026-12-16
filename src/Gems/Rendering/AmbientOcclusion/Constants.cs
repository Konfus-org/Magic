using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Graph;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The twin of <c>CacaoConstants</c> in <c>AmbientOcclusion/CACAO.slang</c>: what its passes need of
/// <c>FfxCacaoConstants</c> in ffx_cacao.h, and the heap ids of what they read and write.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CacaoConstants
{
    public Vector2 DepthUnpackConsts;

    public Vector2 NdcToViewMul;

    public Vector2 NdcToViewAdd;

    public float EffectRadius;

    public float EffectShadowStrength;

    public float EffectShadowPow;

    public float EffectShadowClamp;

    public float EffectFadeOutMul;

    public float EffectFadeOutAdd;

    public float EffectHorizonAngleThreshold;

    public float EffectSamplingRadiusNearLimitRec;

    public float DepthPrecisionOffsetMod;

    public float NegRecEffectRadius;

    public float InvSharpness;

    public float DetailAOStrength;

    public uint ViewWidth;

    public uint ViewHeight;

    /// <summary>
    /// The pixels of one of the four layers.
    /// </summary>
    public uint LayerWidth;

    public uint LayerHeight;

    /// <summary>
    /// The pixels from a layer to the next in the textures that hold the four.
    /// </summary>
    public uint LayerStrideX;

    public uint LayerStrideY;

    public uint View;

    public uint DepthIn;

    public uint NormalIn;

    public uint DeinterleavedDepth;

    public uint SsaoBufferPing;

    public uint SsaoBufferPong;

    public uint Output;

    public uint LinearClampSampler;
}

/// <summary>
/// The twin of <c>SurfaceOcclusionConstants</c> in <c>AmbientOcclusion/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceOcclusionConstants
{
    public uint View;
    public uint Depth;
    public uint Normal;
    public uint Layers;
    public uint Occlusion;
    public uint DeinterleavedDepth;
    public uint LayerStrideX;
    public uint LayerStrideY;
    public uint OcclusionWidth;
    public uint OcclusionHeight;
    public ImageRef SurfaceOcclusion;
}
