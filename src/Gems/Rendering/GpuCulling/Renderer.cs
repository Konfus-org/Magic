using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.GpuCulling;

/// <summary>
/// The culling of each view: a port of Bevy's GPU mesh preprocessing with two-phase occlusion culling
/// (<c>bevy_pbr/src/render/gpu_preprocess.rs</c>) and its depth pyramid
/// (<c>bevy_core_pipeline/src/mip_generation/experimental/depth.rs</c>), Bevy v0.20.1, MIT or Apache-2.0.
/// </summary>
/// <remarks>
/// <para>
/// The passes run in Bevy's order. The early culling tests each instance against the depth pyramid that the last
/// frame left, and the early prepass draws what it keeps. Then the early pyramid is built from that depth, and the
/// late culling tests the rest against it. The late pyramid is built after the frame's prepass, at the post effects,
/// as Bevy's <c>late_downsample_depth</c> in <c>Core3dSystems::PostProcess</c>, for the next frame.
/// </para>
/// <para>
/// Changes from the source: each instance is one draw, so the culling writes the indirect draws directly, with no CPU
/// readback. The frustums of the views of the lights follow the forward renderer's frustum of the view, with the near
/// plane at a depth of 1, where Bevy's <c>from_clip_from_world_no_far</c> takes row 3 plus row 2. Render thread.
/// </para>
/// </remarks>
public sealed class Renderer : IRender<CullInputs, DrawLists>
{
    /// <summary>
    /// How much the camera may magnify a mesh's impostor before the mesh draws itself: a mesh draws as its impostor
    /// while its bounding sphere covers fewer pixels than this many times the texels of a view of its impostor's
    /// atlas. The shadow maps never magnify an impostor.
    /// </summary>
    private const float CameraImpostorMagnification = 2;

    /// <summary>
    /// Threads in a group of the culling passes, as the shaders' <c>numthreads</c>.
    /// </summary>
    private const int CullGroupSize = 64;

    /// <summary>
    /// Texels of the depth buffer, along each side, that a group of the first downsample covers.
    /// </summary>
    private const int DownsampleGroupTexels = 64;

    /// <summary>
    /// The levels of the pyramid that the first downsample writes: the second writes the rest.
    /// </summary>
    private const int FirstDownsampleLevels = 6;

    /// <summary>
    /// The texels of one shadow view's receiver mask with its pyramid, as <c>MASK_TEXELS</c> in
    /// <c>GpuCulling/ReceiverMask.slang</c>.
    /// </summary>
    private const int ReceiverMaskTexels = 1365;

    /// <summary>
    /// The pixels from one pixel of the camera's depth that marks the receivers of the caster culling to the next,
    /// along each axis: 2 marks every second one, a quarter of the work. A larger step can miss a receiver that is
    /// thinner than the step, which then takes no shadow from a caster that only it sees.
    /// </summary>
    private const int ReceiverPixelStep = 2;

    private readonly GpuCullingSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _cullEarly;

    private readonly ShaderEntry _cullLate;

    private readonly ShaderEntry _cullLightViews;

    private readonly ShaderEntry _buildIndirect;

    private readonly ShaderEntry _scatter;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _markReceivers;

    private readonly ShaderEntry _reduceReceivers;

    internal Renderer(GpuCullingSettings settings, IGraphicsApi gpu, AssetManager assets)
    {
        _settings = settings;
        _gpu = gpu;
        _cullEarly = PassShaders.GetEntry(assets, "GpuCulling/Cull", "CullInstancesEarly");
        _cullLate = PassShaders.GetEntry(assets, "GpuCulling/Cull", "CullInstancesLate");
        _cullLightViews = PassShaders.GetEntry(assets, "GpuCulling/Cull", "CullLightViews");
        _buildIndirect = PassShaders.GetEntry(assets, "GpuCulling/Cull", "BuildIndirectParameters");
        _scatter = PassShaders.GetEntry(assets, "GpuCulling/Cull", "ScatterInstances");
        _downsampleFirst = PassShaders.GetEntry(assets, "GpuCulling/DownsampleDepth", "DownsampleDepthFirst");
        _downsampleSecond = PassShaders.GetEntry(assets, "GpuCulling/DownsampleDepth", "DownsampleDepthSecond");
        _markReceivers = PassShaders.GetEntry(assets, "GpuCulling/ReceiverMask", "cs_mark_receivers");
        _reduceReceivers = PassShaders.GetEntry(assets, "GpuCulling/ReceiverMask", "cs_reduce_receivers");
    }

    /// <summary>
    /// Culls the instances of one view, and of each view of its lights, into the lists of draws.
    /// </summary>
    public DrawLists? Render(in RenderFrame frame, RenderGraph graph, in CullInputs input)
    {
        ForwardView view = input.View;
        GpuScene scene = input.Scene;
        ReadOnlySpan<Matrix4x4> shadowViews = input.Shadows is { } shadows ? shadows.ClipFromWorld.Span : [];
        ReadOnlySpan<FrustumPlanes> shadowFrustums = input.Shadows is { } held ? held.Frustums.Span : [];
        ReadOnlySpan<float> shadowTexels = input.Shadows is { } sizes ? sizes.TexelSizes.Span : [];
        ReadOnlySpan<float> shadowMinRadii = input.Shadows is { } radii ? radii.MinCasterRadii.Span : [];
        ReadOnlySpan<Matrix4x4> skyViews = input.Sky is { } sky ? sky.ClipFromWorld.Span : [];
        ReadOnlySpan<FrustumPlanes> skyFrustums = input.Sky is { } skyHeld ? skyHeld.Frustums.Span : [];
        ReadOnlySpan<float> skyTexels = input.Sky is { } skySizes ? skySizes.TexelSizes.Span : [];
        int lightViewCount = shadowViews.Length + skyViews.Length;
        int listCount = DrawLists.FirstShadowList + lightViewCount;
        int batchCount = scene.Batches.Length;

        // Bevy's ViewDepthPyramid::new: the size of the depth buffer rounded down to the previous power of two.
        Size pyramidSize = new(PreviousPowerOfTwo(view.Size.Width), PreviousPowerOfTwo(view.Size.Height));
        int pyramidLevels = TextureDescription.GetFullLevels(pyramidSize.Width, pyramidSize.Height);
        const BufferUsages Indirect = BufferUsages.Storage | BufferUsages.Indirect;
        Result<GpuBuffer> arguments = _gpu.GetBuffer(
            new BufferDescription(
                "Draw arguments",
                RoundUp((long)listCount * scene.DrawCount * DrawLists.ArgumentBytes),
                Indirect
            ),
            view.Index
        );
        Result<GpuBuffer> counts = _gpu.GetBuffer(
            new BufferDescription("Draw counts", RoundUp((long)listCount * batchCount * sizeof(uint)), Indirect),
            view.Index
        );
        Result<GpuBuffer> impostorArguments = _gpu.GetBuffer(
            new BufferDescription(
                "Impostor draw arguments",
                RoundUp((long)listCount * batchCount * DrawLists.ImpostorArgumentBytes),
                Indirect
            ),
            view.Index
        );
        Result<GpuBuffer> impostorCounts = _gpu.GetBuffer(
            new BufferDescription(
                "Impostor draw counts",
                RoundUp((long)listCount * batchCount * sizeof(uint)),
                Indirect
            ),
            view.Index
        );
        long listSlots = (long)listCount * Math.Max(scene.InstanceCount, 1);

        // The keys of a list: one for each draw, then one impostor key for each batch.
        long listKeys = (long)listCount * Math.Max(scene.DrawCount + batchCount, 1);
        Result<GpuBuffer> keyCounts = _gpu.GetBuffer(
            new BufferDescription("Draw key counts", RoundUp(listKeys * sizeof(uint))),
            view.Index
        );
        Result<GpuBuffer> keyBases = _gpu.GetBuffer(
            new BufferDescription("Draw key bases", RoundUp(listKeys * sizeof(uint))),
            view.Index
        );
        Result<GpuBuffer> kept = _gpu.GetBuffer(
            new BufferDescription("Kept instances", RoundUp(listSlots * 2 * sizeof(uint))),
            view.Index
        );
        Result<GpuBuffer> slots = _gpu.GetBuffer(
            new BufferDescription("Instance slots", RoundUp(listSlots * sizeof(uint))),
            view.Index
        );
        Result<GpuBuffer> workItems = _gpu.GetBuffer(
            new BufferDescription("Late work items", RoundUp(((long)scene.InstanceCount + 1) * sizeof(uint))),
            view.Index
        );
        Result<GpuBuffer> lateDispatch = _gpu.GetBuffer(
            new BufferDescription(
                "Late dispatch",
                Marshal.SizeOf<LatePreprocessWorkItemIndirectParameters>(),
                Indirect
            ),
            view.Index
        );
        Result<GpuBuffer> lightFrustums = _gpu.GetBuffer(
            new BufferDescription(
                "Light frustums",
                RoundUp((long)Math.Max(lightViewCount, 1) * Marshal.SizeOf<FrustumPlanes>())
            ),
            view.Index
        );
        Result<GpuBuffer> lightTexels = _gpu.GetBuffer(
            new BufferDescription("Light texels", RoundUp((long)Math.Max(lightViewCount, 1) * 2 * sizeof(float))),
            view.Index
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Cull constants", Marshal.SizeOf<CullConstants>()),
            view.Index
        );
        Result<GpuTexture> pyramid = _gpu.GetTexture(
            new TextureDescription(
                "Depth pyramid",
                pyramidSize.Width,
                pyramidSize.Height,
                GpuFormat.R32Sfloat,
                TextureUsages.Storage | TextureUsages.Sampled,
                pyramidLevels
            ),
            view.Index
        );
        Result<GpuSampler> sampler = _gpu.GetSampler(
            new SamplerDescription { Filter = TextureFilter.Nearest, Wrap = TextureWrap.Clamp }
        );
        Result found = Result.FindFailure(
            arguments,
            counts,
            impostorArguments,
            impostorCounts,
            keyCounts,
            keyBases,
            kept,
            slots,
            workItems,
            lateDispatch,
            lightFrustums,
            lightTexels,
            constants,
            pyramid,
            sampler
        );
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The culling's buffers were not made", found.Error);

            return null;
        }

        int maskedCount = Math.Min(input.Shadows?.MaskedCount ?? 0, shadowViews.Length);
        ReceiverMasks? masks = GetReceiverMasks(frame, graph, input, shadowViews[..maskedCount]);
        CullConstants row = new()
        {
            View = view.View.Id,
            Instances = scene.Instances.Id,
            Meshes = scene.Meshes.Id,
            Batches = scene.BatchRows.Id,
            Lods = input.Lods?.Levels.Id ?? 0,
            Arguments = arguments.Value.Id,
            Counts = counts.Value.Id,
            GroupMeshes = scene.Groups.Id,
            KeyCounts = keyCounts.Value.Id,
            KeyBases = keyBases.Value.Id,
            Kept = kept.Value.Id,
            Slots = slots.Value.Id,
            LateWorkItems = workItems.Value.Id,
            LateDispatch = lateDispatch.Value.Id,
            LightViews = lightFrustums.Value.Id,
            LightTexels = lightTexels.Value.Id,
            InstanceCount = (uint)scene.InstanceCount,
            DrawCount = (uint)scene.DrawCount,
            BatchCount = (uint)batchCount,
            ShadowViewCount = (uint)shadowViews.Length,
            DepthPyramidLevels = (uint)pyramidLevels,
            LodPixelError = _settings.LodPixelError,
            ImpostorMagnification = CameraImpostorMagnification,
            PicturePixelScale = (float)view.Size.Height / Math.Max(view.OutputSize.Height, 1),
            ListCount = (uint)listCount,
            LightViewCount = (uint)lightViewCount,
            ImpostorArguments = impostorArguments.Value.Id,
            ImpostorCounts = impostorCounts.Value.Id,
            Impostors = input.Impostors?.Table.Id ?? 0,
            FittedCascades = input.Shadows?.FittedCascades.Id ?? 0,
            FittedCascadeCount = (uint)(input.Shadows?.FittedCascadeCount ?? 0),
            ReceiverMasks = masks?.Masks.Id ?? 0,
            LightClipFromWorld = masks?.ClipFromWorld.Id ?? 0,
            MaskedViewCount = (uint)maskedCount,
        };

        // Bevy's reset_indirect_batch_sets: the instances counted into each draw, and the draws of each batch of each
        // list, start from none. Building a list's draws counts the draws of each of its batches.
        graph.Clear(keyCounts.Value);
        graph.Clear(counts.Value);

        Span<FrustumPlanes> frustums = graph.Upload<FrustumPlanes>(lightFrustums.Value, lightViewCount);
        // Each light view's texel size, then each one's least caster radius.
        Span<float> texels = graph.Upload<float>(lightTexels.Value, lightViewCount * 2);
        texels.Clear();
        shadowTexels.CopyTo(texels);
        skyTexels.CopyTo(texels[shadowViews.Length..]);
        shadowMinRadii.CopyTo(texels[lightViewCount..]);
        bool isSent =
            frustums.Length == lightViewCount
            && graph.Upload(constants.Value, [row])
            && graph.Upload(workItems.Value, [0u])
            && graph.Upload(lateDispatch.Value, [new LatePreprocessWorkItemIndirectParameters(0, 1, 1)]);
        if (!isSent)
        {
            frame.FailUpload("The culling's rows were not sent");

            return null;
        }

        // The shadow gem gives each shadow view's frustum, which a point or spot light ends at its range.
        shadowFrustums.CopyTo(frustums);

        // The sky occlusion gem gives each of its views from above, after them.
        skyFrustums.CopyTo(frustums[shadowViews.Length..]);

        ReadOnlySpan<GpuResource> reads =
        [
            constants.Value,
            view.View,
            scene.Instances,
            scene.Meshes,
            scene.BatchRows,
            input.Lods?.Levels ?? GpuBuffer.None,
            scene.Groups,
            input.Impostors?.Table ?? GpuBuffer.None,
        ];
        uint cullGroups = (uint)((scene.InstanceCount + CullGroupSize - 1) / CullGroupSize);

        // One group builds the draws of each batch of a list, and one at least.
        uint batchGroups = (uint)Math.Max(batchCount, 1);

        // The early culling, against the last frame's pyramid: none after a reset, so that it occludes nothing.
        graph
            .Compute(
                "Cull instances early",
                _cullEarly,
                new GpuConstants(constants.Value.Id, view.IsReset ? 0 : pyramid.Value.Id),
                ForwardStages.CullEarly
            )
            .Reads(reads)
            .Reads(pyramid.Value)
            .Writes(keyCounts.Value, kept.Value, workItems.Value, lateDispatch.Value)
            .Dispatch(cullGroups);
        Draws lists = new(
            constants.Value,
            arguments.Value,
            counts.Value,
            impostorArguments.Value,
            impostorCounts.Value,
            keyCounts.Value,
            keyBases.Value,
            kept.Value,
            slots.Value,
            workItems.Value
        );
        BuildDraws(graph, lists, reads, DrawLists.EarlyList, 1, cullGroups, batchGroups, ForwardStages.CullEarly);

        // The views of the lights are culled once the whole prepass is drawn, after the shadow gem fits the sun's
        // cascades to its depth in the same stage, so that the culling reads the cascades of this frame.
        GpuBuffer fitted = input.Shadows?.FittedCascades ?? GpuBuffer.None;

        // The receivers that the camera sees, marked into each shadow view's mask, then each mask's pyramid.
        if (masks is { } receivers)
        {
            GpuConstants receiverHeader = new(receivers.Constants.Id);
            int step = ReceiverPixelStep;
            graph
                .Compute("Mark receivers", _markReceivers, receiverHeader, ForwardStages.ShadowSetup)
                .Reads(receivers.Constants, receivers.ClipFromWorld, view.View, view.Depth, fitted)
                .Writes(receivers.Masks)
                .DispatchOver((view.Size.Width + step - 1) / step, (view.Size.Height + step - 1) / step);
            graph
                .Compute("Reduce receivers", _reduceReceivers, receiverHeader, ForwardStages.ShadowSetup)
                .Reads(receivers.Constants)
                .Writes(receivers.Masks)
                .Dispatch((uint)receivers.ViewCount);
        }

        if (lightViewCount > 0)
        {
            graph
                .Compute(
                    "Cull light views",
                    _cullLightViews,
                    new GpuConstants(constants.Value.Id),
                    ForwardStages.ShadowSetup
                )
                .Reads(reads)
                .Reads(lightFrustums.Value, lightTexels.Value, fitted)
                .Reads(masks?.Masks ?? GpuBuffer.None, masks?.ClipFromWorld ?? GpuBuffer.None)
                .Writes(keyCounts.Value, kept.Value)
                .Dispatch(cullGroups, (uint)lightViewCount);
            BuildDraws(
                graph,
                lists,
                reads,
                DrawLists.FirstShadowList,
                lightViewCount,
                cullGroups,
                batchGroups,
                ForwardStages.ShadowSetup
            );
        }

        // Bevy's early_downsample_depth, from the early prepass, then the late culling against it.
        BuildDepthPyramid(
            graph,
            "Depth pyramid early",
            view,
            sampler.Value,
            pyramid.Value,
            pyramidLevels,
            ForwardStages.DepthPyramid
        );
        graph
            .Compute(
                "Cull instances late",
                _cullLate,
                new GpuConstants(constants.Value.Id, pyramid.Value.Id),
                ForwardStages.CullLate
            )
            .Reads(reads)
            .Reads(pyramid.Value, workItems.Value)
            .Writes(keyCounts.Value, kept.Value)
            .Indirect(lateDispatch.Value)
            .DispatchIndirect(lateDispatch.Value, 0);
        graph
            .Compute(
                "Build draws",
                _buildIndirect,
                new GpuConstants(constants.Value.Id, DrawLists.LateList),
                ForwardStages.CullLate
            )
            .Reads(reads)
            .Reads(keyCounts.Value)
            .Writes(arguments.Value, counts.Value, impostorArguments.Value, impostorCounts.Value, keyBases.Value)
            .Dispatch(batchGroups);
        graph
            .Compute(
                "Scatter instances",
                _scatter,
                new GpuConstants(constants.Value.Id, DrawLists.LateList),
                ForwardStages.CullLate
            )
            .Reads(reads)
            .Reads(kept.Value, keyBases.Value, workItems.Value)
            .Writes(slots.Value)
            .Indirect(lateDispatch.Value)
            .DispatchIndirect(lateDispatch.Value, 0);

        // Bevy's late_downsample_depth, from the whole prepass, for the next frame's early culling.
        BuildDepthPyramid(
            graph,
            "Depth pyramid late",
            view,
            sampler.Value,
            pyramid.Value,
            pyramidLevels,
            ForwardStages.PostEffects
        );

        return new DrawLists
        {
            Arguments = arguments.Value,
            Counts = counts.Value,
            ImpostorArguments = impostorArguments.Value,
            ImpostorCounts = impostorCounts.Value,
            Slots = slots.Value,
            Indices = input.Lods?.Indices ?? scene.Indices,
            DrawCount = scene.DrawCount,
            BatchCount = batchCount,
        };
    }

    /// <summary>
    /// Bevy's <c>previous_power_of_two</c>: <paramref name="x"/> rounded down to a power of two.
    /// </summary>
    private static int PreviousPowerOfTwo(int x) => 1 << BitOperations.Log2((uint)x);

    private static long RoundUp(long bytes) => (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes, 256));

    /// <summary>
    /// The buffers of the shadow views' receiver masks, with each view's matrix and the constants of their passes; null
    /// when the setting is off, no view casts shadows or a shader is not ready.
    /// </summary>
    private ReceiverMasks? GetReceiverMasks(
        in RenderFrame frame,
        RenderGraph graph,
        in CullInputs input,
        ReadOnlySpan<Matrix4x4> shadowViews
    )
    {
        if (
            shadowViews.IsEmpty
            || _gpu.GetState(_markReceivers) != GpuState.Ready
            || _gpu.GetState(_reduceReceivers) != GpuState.Ready
        )
            return null;

        ForwardView view = input.View;
        Result<GpuBuffer> masks = _gpu.GetBuffer(
            new BufferDescription(
                "Receiver masks",
                RoundUp((long)shadowViews.Length * ReceiverMaskTexels * sizeof(uint))
            ),
            view.Index
        );
        Result<GpuBuffer> matrices = _gpu.GetBuffer(
            new BufferDescription(
                "Shadow view matrices",
                RoundUp((long)shadowViews.Length * Marshal.SizeOf<Matrix4x4>())
            ),
            view.Index
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Receiver mask constants", Marshal.SizeOf<ReceiverMaskConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(masks, matrices, constants);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The receiver masks were not made", found.Error);

            return null;
        }

        ReceiverMaskConstants row = new()
        {
            View = view.View.Id,
            Depth = view.Depth.Id,
            ClipFromWorld = matrices.Value.Id,
            Fitted = input.Shadows?.FittedCascades.Id ?? 0,
            FittedCount = (uint)(input.Shadows?.FittedCascadeCount ?? 0),
            Masks = masks.Value.Id,
            ViewCount = (uint)shadowViews.Length,
            PixelStep = ReceiverPixelStep,
        };
        // The masks start with no receiver; the matrices of the cascades that the GPU fits are replaced by theirs.
        graph.Clear(masks.Value);
        if (!graph.Upload(matrices.Value, shadowViews) || !graph.Upload(constants.Value, [row]))
        {
            frame.FailUpload("The receiver masks were not made");

            return null;
        }

        return new ReceiverMasks(masks.Value, matrices.Value, constants.Value, shadowViews.Length);
    }

    /// <summary>
    /// Builds the draws of <paramref name="count"/> lists from <paramref name="first"/> on, after their culling: each
    /// key's draw with its kept instances, in <paramref name="batchGroups"/> groups for each list, one for each batch,
    /// then each kept instance in its slot.
    /// </summary>
    private void BuildDraws(
        RenderGraph graph,
        in Draws lists,
        ReadOnlySpan<GpuResource> reads,
        int first,
        int count,
        uint cullGroups,
        uint batchGroups,
        RenderStage stage
    )
    {
        graph
            .Compute("Build draws", _buildIndirect, new GpuConstants(lists.Constants.Id, (uint)first), stage)
            .Reads(reads)
            .Reads(lists.KeyCounts)
            .Writes(lists.Arguments, lists.Counts, lists.ImpostorArguments, lists.ImpostorCounts, lists.KeyBases)
            .Dispatch(batchGroups, (uint)count);
        graph
            .Compute("Scatter instances", _scatter, new GpuConstants(lists.Constants.Id, (uint)first), stage)
            .Reads(reads)
            .Reads(lists.Kept, lists.KeyBases, lists.WorkItems)
            .Writes(lists.Slots)
            .Dispatch(cullGroups, (uint)count);
    }

    /// <summary>
    /// Bevy's <c>ViewDepthPyramid::downsample_depth_with_ctx</c>: the depth pyramid of the view's depth, with the
    /// least depth of each 2x2 texels.
    /// </summary>
    /// <remarks>
    /// Each level that the shader sees must have sides that are powers of two for a conservative downsample. So it
    /// reads the depth as if it were scaled up to sides of the next power of two, and doubled when a side is one
    /// already, so the top level loses no precision. Despite the name "single-pass downsampling", it takes two passes,
    /// as nothing makes the first pass's writes visible to its other groups.
    /// </remarks>
    private void BuildDepthPyramid(
        RenderGraph graph,
        string name,
        in ForwardView view,
        GpuSampler sampler,
        GpuTexture pyramid,
        int levels,
        RenderStage stage
    )
    {
        int virtualWidth = (int)BitOperations.RoundUpToPowerOf2((uint)view.Size.Width + 1);
        int virtualHeight = (int)BitOperations.RoundUpToPowerOf2((uint)view.Size.Height + 1);
        GpuConstants header = new(view.Depth.Id, sampler.Id, pyramid.Id, (uint)levels);
        graph
            .Compute(name, _downsampleFirst, header, stage)
            .Reads(view.Depth)
            .Writes(pyramid)
            .Dispatch(
                (uint)((virtualWidth + DownsampleGroupTexels - 1) / DownsampleGroupTexels),
                (uint)((virtualHeight + DownsampleGroupTexels - 1) / DownsampleGroupTexels)
            );
        if (levels > FirstDownsampleLevels)
            graph.Compute(name, _downsampleSecond, header, stage).Writes(pyramid).Dispatch(1);
    }
}

/// <summary>
/// What the culling takes: the view, the scene, the views of the lights, and the levels of detail of the meshes.
/// </summary>
public readonly record struct CullInputs(
    ForwardView View,
    GpuScene Scene,
    ShadowViews? Shadows,
    MeshLods? Lods,
    SkyOcclusionViews? Sky,
    Impostors? Impostors
);

/// <summary>
/// The twin of <c>CullConstants</c> in <c>GpuCulling/Cull.slang</c>: the heap ids and counts of a view's culling.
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
    public uint GroupMeshes;
    public uint KeyCounts;
    public uint KeyBases;
    public uint Kept;
    public uint Slots;
    public uint LateWorkItems;
    public uint LateDispatch;
    public uint LightViews;
    public uint LightTexels;
    public uint InstanceCount;
    public uint DrawCount;
    public uint BatchCount;
    public uint ShadowViewCount;
    public uint DepthPyramidLevels;
    public float LodPixelError;
    public uint ListCount;
    public uint LightViewCount;

    public uint ImpostorArguments;

    public uint ImpostorCounts;

    public uint Impostors;

    /// <summary>
    /// The sun's cascades that the shadow gem fits on the GPU, which replace the first light views.
    /// </summary>
    public uint FittedCascades;

    public uint FittedCascadeCount;

    /// <summary>
    /// The receiver mask of each shadow view; 0 to keep every caster in a view's frustum.
    /// </summary>
    public uint ReceiverMasks;

    public uint LightClipFromWorld;

    /// <summary>
    /// How much an impostor may be magnified before its mesh draws itself.
    /// </summary>
    public float ImpostorMagnification;

    /// <summary>
    /// How many of the first shadow views have a receiver mask (<see cref="ShadowViews.MaskedCount"/>).
    /// </summary>
    public uint MaskedViewCount;

    /// <summary>
    /// The height of the view that the camera draws over the height of the picture: under 1 when a gem upscales.
    /// </summary>
    public float PicturePixelScale;
}

/// <summary>
/// The buffers of the shadow views' receiver masks: the masks, each view's matrix and the constants of their passes.
/// </summary>
internal readonly record struct ReceiverMasks(
    GpuBuffer Masks,
    GpuBuffer ClipFromWorld,
    GpuBuffer Constants,
    int ViewCount
);

/// <summary>
/// The twin of <c>ReceiverMaskConstants</c> in <c>GpuCulling/ReceiverMask.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ReceiverMaskConstants
{
    public uint View;
    public uint Depth;
    public uint ClipFromWorld;
    public uint Fitted;
    public uint FittedCount;
    public uint Masks;
    public uint ViewCount;
    public uint PixelStep;
}

/// <summary>
/// The twin of <c>LatePreprocessWorkItemIndirectParameters</c> in <c>GpuCulling/Cull.slang</c>: the groups of the
/// late culling's indirect dispatch.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct LatePreprocessWorkItemIndirectParameters(
    uint DispatchX,
    uint DispatchY,
    uint DispatchZ
);

/// <summary>
/// The buffers that build a view's draws from its culling.
/// </summary>
internal readonly record struct Draws(
    GpuBuffer Constants,
    GpuBuffer Arguments,
    GpuBuffer Counts,
    GpuBuffer ImpostorArguments,
    GpuBuffer ImpostorCounts,
    GpuBuffer KeyCounts,
    GpuBuffer KeyBases,
    GpuBuffer Kept,
    GpuBuffer Slots,
    GpuBuffer WorkItems
);
