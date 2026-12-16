using System.Numerics;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>ContactShadowsConstants</c> in <c>ShadowMaps/ContactShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ContactShadowsConstants
{
    public uint View;
    public uint Depth;
    public uint DepthLinearSampler;
    public uint DepthNearestSampler;
    public uint Mask;
    public Vector3 DirectionToLight;
}

/// <summary>
/// The twin of <c>SetupCascadesConstants</c> in <c>ShadowMaps/SetupCascades.slang</c>: what the GPU fits the sun's
/// cascades from.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SetupCascadesConstants
{
    public GpuBuffer Bounds;
    public GpuBuffer Fitted;
    public CascadeViewRows ViewRows;
    public Matrix4x4 WorldFromView;
    public Vector3 DirectionToLight;
    public float TanHalfFov;
    public float AspectRatio;
    public float MaximumDistance;
    public CascadeSizes TextureSizes;
    public uint CascadeCount;
    public float OverlapProportion;
    public float Exposure;
    public uint FrameCount;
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
    /// Metres that each near plane moves towards the sun (the constant <c>SunCasterReach</c> of
    /// <see cref="Renderer"/>).
    /// </summary>
    public float CasterReach;

    public FarCasterViewRows FarCasterViewRows;

    /// <summary>
    /// The texels along an edge of a far caster map.
    /// </summary>
    public float FarCasterTextureSize;

    public uint FarCasterMapCount;

    /// <summary>
    /// Metres that the near plane of a far caster map moves towards the sun (the constant
    /// <c>SunFarCasterReach</c> of <see cref="Renderer"/>).
    /// </summary>
    public float FarCasterReach;
}

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ShadowMaps/Shadows.slang</c>: what the pass of the surfaces' shadows reads
/// of the shadow maps.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ShadowConstants
{
    public CascadeMaps Cascades;
    public FarCasterMaps FarCasters;
    public GpuSampler Sampler;

    /// <summary>
    /// A <see cref="GpuShadowLight"/> row for each clustered light, by its index.
    /// </summary>
    public GpuBuffer Lights;

    /// <summary>
    /// The <see cref="GpuCullView"/> rows of the sun's cascades that the GPU fits in this frame, each with its far
    /// bound in <see cref="GpuCullView.Extra"/>, then the rows of the far caster maps.
    /// </summary>
    public GpuBuffer FittedViews;

    /// <summary>
    /// How many rows <see cref="FittedViews"/> holds; 0 before the passes that fit them are ready, when the sun
    /// casts no shadow.
    /// </summary>
    public uint FittedCount;

    /// <summary>
    /// How many of the first cascades have a far caster map: none in a capture view.
    /// </summary>
    public uint FarCasterCount;
}

/// <summary>
/// The twin of <c>SurfaceShadowsConstants</c> in <c>ShadowMaps/SurfaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceShadowsConstants
{
    public uint View;
    public uint Depth;
    public uint Normal;
    public uint Layers;
    public uint Shadows;
    public uint ContactShadows;
    public GpuBuffer Lights;
    public GpuBuffer ShadowedLights;
    public uint ShadowedPoints;
    public uint ShadowedCount;
    public GpuDirectionalLight Sun;
    public ImageRef DirectionalVisibility;
    public ImageRef LocalLightVisibility;
}
