using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>CullConstants</c> in <c>DeferredRendering/Culling/Cull.slang</c>: the heap ids and counts of a
/// view's culling.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CullConstants
{
    public GpuBuffer View;
    public GpuBuffer Instances;
    public GpuBuffer Meshes;
    public GpuBuffer Batches;
    public GpuBuffer MeshLevels;
    public GpuBuffer Arguments;
    public GpuBuffer Counts;
    public GpuBuffer Draws;
    public GpuBuffer KeyCounts;
    public GpuBuffer KeyBases;
    public GpuBuffer Kept;
    public GpuBuffer Slots;
    public GpuBuffer LateWorkItems;
    public GpuBuffer LateDispatch;
    public GpuBuffer LightFrustums;
    public GpuBuffer LightTexels;
    public GpuBuffer LightModes;
    public uint InstanceCount;
    public uint DrawCount;
    public uint BatchCount;
    public uint CasterViewCount;
    public uint DepthPyramidLevels;
    public float DetailTolerance;
    public GpuBuffer ProxyArguments;
    public GpuBuffer ProxyCounts;
    public GpuBuffer ProxyTexels;

    /// <summary>
    /// The GPU views, which replace the first caster views.
    /// </summary>
    public GpuBuffer GpuViews;

    public uint GpuViewCount;

    /// <summary>
    /// The receiver mask of each caster view; 0 to keep every caster in a view's frustum.
    /// </summary>
    public GpuBuffer ReceiverMasks;

    public GpuBuffer LightClipFromWorld;

    /// <summary>
    /// How many of the first caster views have a receiver mask (<see cref="CasterViews.MaskedViewCount"/>).
    /// </summary>
    public uint MaskedViewCount;

    /// <summary>
    /// The height of the view that the camera draws over the height of the picture: under 1 when a gem upscales.
    /// </summary>
    public float PicturePixelScale;
}
