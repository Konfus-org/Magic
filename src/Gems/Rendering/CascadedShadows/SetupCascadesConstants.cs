using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>SetupCascadesConstants</c> in <c>CascadedShadows/SetupCascades.slang</c>: what the GPU fits the sun's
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
    /// The rows of the sun's views that the surfaces step reads.
    /// </summary>
    /// <remarks>
    /// The fitted rows of the first views come first, then the rows that the kept maps were drawn with.
    /// </remarks>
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
