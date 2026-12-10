using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Graphics;

namespace Magic.ShadowMaps;

// The C# twins of the structs that the gem's shaders read. Each has the bytes of its Slang struct, whose module its
// summary names: scalar layout.

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ShadowMaps/Shadows.slang</c>: what the shading reads of the shadow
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
    /// The <see cref="GpuCullView"/> rows of the sun's cascades that the GPU fits in this frame, each with its far
    /// bound in <see cref="GpuCullView.Extra"/>.
    /// </summary>
    public GpuBuffer FittedViews;

    /// <summary>
    /// How many rows <see cref="FittedViews"/> holds; 0 before the passes that fit them are ready, when the sun
    /// casts no shadow.
    /// </summary>
    public uint FittedCount;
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
    /// Metres that each near plane moves towards the sun (the constant <c>SunCasterReach</c> of <see cref="Renderer"/>).
    /// </summary>
    public float CasterReach;
}

/// <summary>
/// The texels along an edge of each cascade's map.
/// </summary>
[InlineArray(Renderer.CascadeCount)]
internal struct CascadeSizes
{
    private float _first;
}

/// <summary>
/// The view row of each cascade's map, which the GPU writes.
/// </summary>
[InlineArray(Renderer.CascadeCount)]
internal struct CascadeViewRows
{
    private GpuBuffer _first;
}

/// <summary>
/// The twin of <c>GpuShadowLight</c> in <c>ShadowMaps/Shadows.slang</c>: the maps of one clustered light.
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
[InlineArray(Renderer.CascadeCount)]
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

/// <summary>
/// The twin of <c>ContactShadowConstants</c> in <c>ShadowMaps/ContactShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ContactShadowConstants
{
    public uint View;
    public uint Depth;
    public uint DepthLinearSampler;
    public uint DepthNearestSampler;
    public uint Mask;
    public Vector3 DirectionToLight;
    public uint LinearSteps;
    public float Thickness;
    public float Length;
    public uint FrameCount;
}

/// <summary>
/// The twin of <c>SurfaceShadowConstants</c> in <c>ShadowMaps/SurfaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceShadowConstants
{
    public uint View;
    public uint Depth;
    public uint Normals;
    public uint Width;
    public uint Height;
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
