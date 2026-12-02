using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.ForwardRendering;
using Magic.Graphics;

namespace Magic.ShadowMaps;

// The C# twins of the structs that ForwardRendering/Shadows.slang reads. Each has the bytes of its Slang struct:
// scalar layout.

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ForwardRendering/Shadows.slang</c>: what the shading reads of the shadow
/// maps.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ShadowConstants
{
    public CascadeMaps Cascades;
    public GpuSampler Sampler;

    /// <summary>
    /// A <see cref="GpuShadowLight"/> row for each clustered light, by its index.
    /// </summary>
    public GpuBuffer Lights;

    /// <summary>
    /// The <see cref="FittedCascade"/> rows of the sun's cascades that the GPU fits in this frame.
    /// </summary>
    public GpuBuffer FittedCascades;

    /// <summary>
    /// How many rows <see cref="FittedCascades"/> holds; 0 when the light's own cascades hold.
    /// </summary>
    public uint FittedCount;

    /// <summary>
    /// 1 when the sun's penumbra grows with the caster's distance (<see cref="ShadowMapsSettings.IsSunPenumbraOn"/>).
    /// </summary>
    public uint IsSunPenumbraOn;
}

/// <summary>
/// The twin of <c>FittedCascade</c> in <c>ForwardRendering/Lights.slang</c>: a cascade of the sun that the GPU fits.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct FittedCascade
{
    public Matrix4x4 ClipFromWorld;
    public FrustumPlanes Planes;
    public float TexelSize;
    public float FarBound;
    public float MinCasterRadius;
    public float Pad;
}

/// <summary>
/// The twin of <c>CascadeSetup</c> in <c>ShadowMaps/SetupCascades.slang</c>: what the GPU fits the sun's cascades
/// from.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CascadeSetup
{
    public GpuBuffer Bounds;
    public GpuBuffer Fitted;
    public CascadeViewRows ViewRows;
    public Matrix4x4 WorldFromView;
    public Vector3 DirectionToLight;
    public float TanHalfFov;
    public float AspectRatio;
    public float MinimumDistance;
    public float MaximumDistance;
    public float FirstCascadeFarBound;
    public CascadeSizes TextureSizes;
    public uint CascadeCount;
    public float CasterRadiusThreshold;
    public float OverlapProportion;
    public float Exposure;
    public uint FrameCount;
    public uint FitsToDepth;
    public GpuBuffer View;
    public GpuTexture Depth;

    /// <summary>
    /// The light-space box of each cascade's samples: six order-keeping uints each, the min x, y and z, then the max.
    /// </summary>
    public GpuBuffer Partitions;

    /// <summary>
    /// The sun's depth bias in metres, which moves a receiver towards the light, and its normal bias in texels, which
    /// moves it along its normal.
    /// </summary>
    public float ShadowDepthBias;

    public float ShadowNormalBias;

    /// <summary>
    /// Metres that each near plane moves towards the sun (<see cref="ShadowMapsSettings.SunCasterReach"/>).
    /// </summary>
    public float CasterReach;
}

/// <summary>
/// The texels along an edge of each cascade's map.
/// </summary>
[InlineArray(Cascades.MaxCascades)]
internal struct CascadeSizes
{
    private float _first;
}

/// <summary>
/// The view row of each cascade's map, which the GPU writes.
/// </summary>
[InlineArray(Cascades.MaxCascades)]
internal struct CascadeViewRows
{
    private GpuBuffer _first;
}

/// <summary>
/// The twin of <c>GpuShadowLight</c> in <c>ForwardRendering/Shadows.slang</c>: the maps of one clustered light.
/// </summary>
/// <remarks>
/// A point light's six cube faces are in Bevy's order (+X, -X, +Y, -Y, +Z, -Z), and a spot light's map is the first.
/// A light with no map has none.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuShadowLight
{
    public CubeFaceMaps Faces;
}

/// <summary>
/// The map of each cascade, as many as <c>MAX_CASCADES_PER_LIGHT</c>.
/// </summary>
[InlineArray(Cascades.MaxCascades)]
internal struct CascadeMaps
{
    private GpuTexture _first;
}

/// <summary>
/// The map of each face of a cube.
/// </summary>
[InlineArray(LightViews.CubeFaceCount)]
internal struct CubeFaceMaps
{
    private GpuTexture _first;
}
