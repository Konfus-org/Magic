using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;

namespace Magic.Upscaling;

// The C# twins of the structs that Upscaling/Fsr2.slang reads: scalar layout.

/// <summary>
/// Two 32-bit signed integers: HLSL's <c>int2</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct Int2(int X, int Y);

/// <summary>
/// Two 32-bit unsigned integers: HLSL's <c>uint2</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct UInt2(uint X, uint Y);

/// <summary>
/// The twin of <c>Fsr2Constants</c> in <c>Upscaling/Fsr2.slang</c>: AMD's <c>Fsr2Constants</c> of
/// <c>ffx_fsr2_private.h</c>, which <c>ffxFsr2ContextDispatch</c> fills.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct Fsr2Constants
{
    public Int2 RenderSize;
    public Int2 MaxRenderSize;
    public Int2 DisplaySize;
    public Int2 InputColorResourceDimensions;
    public Int2 LumaMipDimensions;
    public int LumaMipLevelToUse;
    public int FrameIndex;
    public Vector4 DeviceToViewDepth;
    public Vector2 JitterOffset;
    public Vector2 MotionVectorScale;
    public Vector2 DownscaleFactor;
    public Vector2 MotionVectorJitterCancellation;
    public float PreExposure;
    public float PreviousFramePreExposure;
    public float TanHalfFov;
    public float JitterPhaseCount;
    public float DeltaTime;
    public float DynamicResChangeFactor;
    public float ViewSpaceToMetersFactor;
}

/// <summary>
/// The twin of <c>Fsr2SpdConstants</c> in <c>Upscaling/Fsr2.slang</c>: AMD's <c>Fsr2SpdConstants</c> of
/// <c>ffx_fsr2.cpp</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct Fsr2SpdConstants
{
    public uint Mips;
    public uint NumWorkGroups;
    public UInt2 WorkGroupOffset;
    public UInt2 RenderSize;
}

/// <summary>
/// The twin of <c>Fsr2RcasConstants</c> in <c>Upscaling/Fsr2.slang</c>: AMD's <c>Fsr2RcasConstants</c> of
/// <c>ffx_fsr2.cpp</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct Fsr2RcasConstants
{
    public uint RcasConfig0;
    public uint RcasConfig1;
    public uint RcasConfig2;
    public uint RcasConfig3;
}

/// <summary>
/// The twin of <c>UpscaleConstants</c> in <c>Upscaling/Fsr2.slang</c>: AMD's three constant buffers and the resources
/// of one view's frame, each named for its resource identifier.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct UpscaleConstants
{
    public Fsr2Constants Fsr2;
    public Fsr2SpdConstants Spd;
    public Fsr2RcasConstants Rcas;
    public GpuTexture InputColor;
    public GpuTexture InputMotionVectors;
    public GpuTexture InputDepth;
    public GpuBuffer AutoExposure;
    public GpuBuffer ReconstructedPreviousNearestDepth;
    public GpuTexture DilatedMotionVectors;
    public GpuTexture PreviousDilatedMotionVectors;
    public GpuTexture DilatedDepth;
    public GpuTexture InternalUpscaledColor;
    public GpuTexture InternalUpscaledColorWrite;
    public GpuTexture LockStatus;
    public GpuTexture LockStatusWrite;
    public GpuTexture LockInputLuma;
    public GpuTexture NewLocks;
    public GpuTexture PreparedInputColor;
    public GpuTexture LumaHistory;
    public GpuTexture LumaHistoryWrite;
    public GpuTexture UpscaledOutput;
    public GpuTexture SceneLuminance;
    public GpuTexture DilatedReactiveMasks;
    public GpuBuffer SpdGlobalAtomic;
    public GpuSampler LinearClamp;
}
