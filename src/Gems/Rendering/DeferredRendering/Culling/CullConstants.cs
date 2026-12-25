using System.Runtime.InteropServices;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>CullConstants</c> in <c>Culling/Cull.slang</c>: the heap ids and counts of a view's culling.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CullConstants
{
    public uint View;
    public uint Instances;
    public uint Meshes;
    public uint Batches;
    public uint Lods;
    public uint Arguments;
    public uint Counts;
    public uint Draws;
    public uint KeyCounts;
    public uint KeyBases;
    public uint Kept;
    public uint Slots;
    public uint LateWorkItems;
    public uint LateDispatch;
    public uint LightViews;
    public uint LightTexels;
    public uint LightModes;
    public uint InstanceCount;
    public uint DrawCount;
    public uint BatchCount;
    public uint ShadowViewCount;
    public uint DepthPyramidLevels;
    public float DetailTolerance;
    public uint ProxyArguments;
    public uint ProxyCounts;
    public uint ProxyTexels;

    /// <summary>
    /// The GPU views, which replace the first caster views.
    /// </summary>
    public uint GpuViews;

    public uint GpuViewCount;

    /// <summary>
    /// The receiver mask of each shadow view; 0 to keep every caster in a view's frustum.
    /// </summary>
    public uint ReceiverMasks;

    public uint LightClipFromWorld;

    /// <summary>
    /// How many of the first shadow views have a receiver mask (<see cref="CasterViews.MaskedViewCount"/>).
    /// </summary>
    public uint MaskedViewCount;

    /// <summary>
    /// The height of the view that the camera draws over the height of the picture: under 1 when a gem upscales.
    /// </summary>
    public float PicturePixelScale;
}

/// <summary>
/// The twin of <c>ReceiverMaskConstants</c> in <c>Culling/ReceiverMask.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ReceiverMaskConstants
{
    public uint View;
    public uint Depth;
    public uint ClipFromWorld;
    public uint GpuViews;
    public uint GpuViewCount;
    public uint Masks;
    public uint ViewCount;
    public uint PixelStep;
}
