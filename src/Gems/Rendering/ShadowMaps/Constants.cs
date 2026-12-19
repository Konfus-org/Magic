using System.Numerics;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>SetupCascadesConstants</c> in <c>ShadowMaps/SetupCascades.slang</c>: what the GPU fits the sun's
/// cascades from.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SetupCascadesConstants
{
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
    /// The fit of each view of the sun in this frame, which <c>KeepSunMaps</c> compares with the fit of a kept map.
    /// </summary>
    public GpuBuffer Fits;

    /// <summary>
    /// How many times wider than its view's fit a kept map is (the constant <c>KeptMapGrowth</c> of
    /// <see cref="Renderer"/>).
    /// </summary>
    public float KeptMapGrowth;

    /// <summary>
    /// The fit that each kept map was drawn with, kept across frames; none in a capture view.
    /// </summary>
    public GpuBuffer KeptFits;

    /// <summary>
    /// The rows of the sun's views that the surfaces step reads: the fitted rows of the first views, then the rows that
    /// the kept maps were drawn with.
    /// </summary>
    public GpuBuffer ShadingRows;

    /// <summary>
    /// The arguments of the draw that clears a kept map, then its count for each kept map: 1 in a frame that draws it.
    /// </summary>
    public GpuBuffer Clears;

    /// <summary>
    /// The first view of the sun whose map is kept.
    /// </summary>
    public uint FirstKeptView;

    /// <summary>
    /// A bit for each kept map that lacks what it was drawn with, which draws it in this frame.
    /// </summary>
    public uint StaleKeptMaps;
}

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ShadowMaps/Shadows.slang</c>: what the pass of the surfaces' shadows reads
/// of the shadow maps.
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
    /// The <see cref="GpuCullView"/> rows of the sun's views: the rows fitted in this frame, then the rows that the
    /// kept maps were drawn with, each with this frame's far bound in <see cref="GpuCullView.Extra"/>.
    /// </summary>
    public GpuBuffer FittedViews;

    /// <summary>
    /// How many rows <see cref="FittedViews"/> holds; 0 before the passes that fit them are ready, when the sun
    /// casts no shadow.
    /// </summary>
    public uint FittedCount;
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
    public GpuBuffer Lights;
    public GpuBuffer ShadowedLights;
    public uint ShadowedPoints;
    public uint ShadowedCount;
    public GpuDirectionalLight Sun;
    public ImageRef DirectionalVisibility;
    public ImageRef LocalLightVisibility;

    /// <summary>
    /// The sun's screen-space shadow (<see cref="ScreenSpaceShadows"/>) at the opaque surfaces; 0 for none.
    /// </summary>
    public uint ScreenSpaceShadow;
}

/// <summary>
/// The twin of <c>ScreenSpaceShadowsConstants</c> in <c>ShadowMaps/ScreenSpaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenSpaceShadowsConstants
{
    public Vector4 LightCoordinate;
    public uint Depth;
    public uint Output;
    public uint Width;
    public uint Height;
}
