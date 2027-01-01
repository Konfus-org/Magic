using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The culling of each view: a port of Bevy's GPU mesh preprocessing with two-phase occlusion culling, and of its depth
/// pyramid.
/// </summary>
/// <remarks>
/// <para>
/// The sources are <c>render/gpu_preprocess.rs</c>
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/render/gpu_preprocess.rs) and
/// <c>mip_generation/experimental/depth.rs</c>,
/// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_core_pipeline/src/mip_generation/experimental/depth.rs,
/// Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
/// </para>
/// <para>
/// The passes run in Bevy's order. The early culling tests each instance against the depth pyramid that the last
/// frame left, and the early prepass draws what it keeps. Then the early pyramid is built from that depth, and the
/// late culling tests the rest against it. The late pyramid is built after the frame's prepass, at the post effects,
/// as Bevy's <c>late_downsample_depth</c> in <c>Core3dSystems::PostProcess</c>, for the next frame.
/// </para>
/// <para>
/// Changes from the source: the instances of one mesh in one batch, at one level of detail, are one draw, and the
/// culling writes the indirect draws directly, with no CPU readback. The frustum of each view of the lights comes with
/// the view (<see cref="CasterViews.Frustums"/>, <see cref="AuxiliaryViews.Frustums"/>). Render thread.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // Threads in a group of the culling passes, as the shaders' numthreads.
    private const int CullGroupSize = 64;

    // The most instances that a world can have: the index of an instance takes the low 24 bits of a slot.
    private const int MaxInstances = (1 << 24) - 1;

    // Texels of the depth buffer, along each side, that a group of the first downsample covers.
    private const int DownsampleGroupTexels = 64;

    // The levels of the pyramid that the first downsample writes: the second writes the rest.
    private const int FirstDownsampleLevels = 6;

    // The texels of one caster view's receiver mask with its pyramid, as MASK_TEXELS in
    // Culling/ReceiverMask.slang.
    private const int ReceiverMaskTexels = 1365;

    // The pixels from one pixel of the camera's depth that marks the receivers of the caster culling to the next,
    // along each axis: 2 marks every second one, a quarter of the work. A larger step can miss a receiver that is
    // thinner than the step, which then takes no shadow from a caster that only it sees.
    private const int ReceiverPixelStep = 2;

    private readonly DeferredRenderingSettings _settings;

    private readonly ShaderEntry _cullEarly;

    private readonly ShaderEntry _cullLate;

    private readonly ShaderEntry _cullLightViews;

    private readonly ShaderEntry _buildIndirect;

    private readonly ShaderEntry _scatter;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _markReceivers;

    private readonly ShaderEntry _reduceReceivers;

    internal Renderer(DeferredRenderingSettings settings, Assets assets)
    {
        _settings = settings;
        _cullEarly = ShaderEntry.Create(assets, "DeferredRendering/Culling/Cull", "CullInstancesEarly");
        _cullLate = ShaderEntry.Create(assets, "DeferredRendering/Culling/Cull", "CullInstancesLate");
        _cullLightViews = ShaderEntry.Create(assets, "DeferredRendering/Culling/Cull", "CullLightViews");
        _buildIndirect = ShaderEntry.Create(assets, "DeferredRendering/Culling/Cull", "BuildIndirectParameters");
        _scatter = ShaderEntry.Create(assets, "DeferredRendering/Culling/Cull", "ScatterInstances");
        _downsampleFirst = ShaderEntry.Create(
            assets,
            "DeferredRendering/Culling/DownsampleDepth",
            "DownsampleDepthFirst"
        );
        _downsampleSecond = ShaderEntry.Create(
            assets,
            "DeferredRendering/Culling/DownsampleDepth",
            "DownsampleDepthSecond"
        );
        _markReceivers = ShaderEntry.Create(assets, "DeferredRendering/Culling/ReceiverMask", "MarkReceivers");
        _reduceReceivers = ShaderEntry.Create(assets, "DeferredRendering/Culling/ReceiverMask", "ReduceReceivers");
    }

    /// <summary>
    /// Culls the instances of one view, and of each view of its lights, into the lists of draws.
    /// </summary>
    public DrawLists? RenderDrawLists(in RenderFrame frame, RenderGraph graph, in CullInputs input)
    {
        if (
            !graph.IsReady(
                frame,
                _cullEarly,
                _cullLate,
                _cullLightViews,
                _buildIndirect,
                _scatter,
                _downsampleFirst,
                _downsampleSecond
            )
        )
        {
            return null;
        }

        RenderView view = input.View;
        GpuWorld world = input.World;
        CasterViews casters = input.Casters ?? default;
        AuxiliaryViews auxiliary = input.Auxiliary ?? default;
        ReadOnlySpan<Matrix4x4> casterViews = casters.ClipFromWorld.Span;
        ReadOnlySpan<GpuFrustum> casterFrustums = casters.Frustums.Span;
        ReadOnlySpan<float> casterTexels = casters.TexelSizes.Span;
        ReadOnlySpan<Matrix4x4> auxiliaryViews = auxiliary.ClipFromWorld.Span;
        ReadOnlySpan<GpuFrustum> auxiliaryFrustums = auxiliary.Frustums.Span;
        ReadOnlySpan<float> auxiliaryTexels = auxiliary.TexelSizes.Span;
        // A slot holds an instance's index in its low 24 bits and the fade of its draw above them (Shading/Mesh.slang).
        if (world.InstanceCount > MaxInstances)
        {
            frame.Fail(
                RenderFailureKind.Resource,
                "The world was not culled",
                $"it has more than {MaxInstances} instances."
            );

            return null;
        }

        int lightViewCount = casterViews.Length + auxiliaryViews.Length;
        int listCount = DrawLists.FirstCasterList + lightViewCount;
        int batchCount = world.Batches.Length;

        // Bevy's ViewDepthPyramid::new: the size of the depth buffer rounded down to the previous power of two.
        Size pyramidSize = new(GetPreviousPowerOfTwo(view.Size.Width), GetPreviousPowerOfTwo(view.Size.Height));
        int pyramidLevels = TextureDescription.GetFullLevelCount(pyramidSize.Width, pyramidSize.Height);
        const BufferUsages Indirect = BufferUsages.Storage | BufferUsages.Indirect;
        GpuBuffer arguments = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.DrawArguments,
                (long)listCount * world.DrawCount * DrawLists.ArgumentBytes,
                Indirect
            )
        );
        GpuBuffer counts = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.DrawCounts,
                (long)listCount * batchCount * sizeof(uint),
                Indirect
            )
        );
        GpuBuffer proxyArguments = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.ProxyDrawArguments,
                (long)listCount * batchCount * DrawLists.ProxyArgumentBytes,
                Indirect
            )
        );
        GpuBuffer proxyCounts = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.ProxyDrawCounts,
                (long)listCount * batchCount * sizeof(uint),
                Indirect
            )
        );
        long listSlots = (long)listCount * Math.Max(world.InstanceCount, 1);

        // The keys of a list: one for each draw, then one proxy key for each batch.
        long listKeys = (long)listCount * Math.Max(world.DrawCount + batchCount, 1);
        GpuBuffer keyCounts = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.DrawKeyCounts, listKeys * sizeof(uint))
        );
        GpuBuffer keyBases = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.DrawKeyBases, listKeys * sizeof(uint))
        );
        GpuBuffer kept = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.KeptInstances, listSlots * 4 * sizeof(uint))
        );
        GpuBuffer slots = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.InstanceSlots, listSlots * 2 * sizeof(uint))
        );
        GpuBuffer workItems = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.LateWorkItems,
                ((long)world.InstanceCount + 1) * sizeof(uint)
            )
        );
        GpuBuffer lateDispatch = graph.GetBuffer(
            frame,
            new BufferDescription(
                DeferredRenderingResources.LateDispatch,
                Unsafe.SizeOf<LatePreprocessWorkItemIndirectParameters>(),
                Indirect
            )
        );
        GpuBuffer lightFrustums = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.LightFrustums,
                (long)Math.Max(lightViewCount, 1) * Unsafe.SizeOf<GpuFrustum>()
            )
        );
        GpuBuffer lightTexels = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.LightTexels,
                (long)Math.Max(lightViewCount, 1) * sizeof(float)
            )
        );
        GpuBuffer lightModes = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.LightModes,
                (long)Math.Max(lightViewCount, 1) * sizeof(uint)
            )
        );
        // The pyramid stays for the next frame's early culling. It is stale while it does not hold a frame's depth.
        Kept<GpuTexture> keptPyramid = graph.GetKept(
            frame,
            new TextureDescription(
                DeferredRenderingResources.DepthPyramid,
                pyramidSize.Width,
                pyramidSize.Height,
                GpuFormat.R32Sfloat,
                TextureUsages.Storage | TextureUsages.Sampled,
                pyramidLevels
            )
        );
        GpuTexture pyramid = keptPyramid.Resource;
        GpuSampler sampler = graph.GetSampler(frame, Samplers.NearestClamp);
        if (frame.LacksResource)
            return null;

        int maskedCount = Math.Min(Math.Min(casters.MaskedViewCount, casters.GpuViewCount), casterViews.Length);
        ReceiverMasks? masks = GetReceiverMasks(frame, graph, view, casters, casterViews[..maskedCount]);
        CullConstants row = new()
        {
            View = view.Row,
            Instances = world.Instances,
            Meshes = world.Meshes,
            Batches = world.BatchRows,
            MeshLevels = input.MeshLevels?.Levels ?? GpuBuffer.None,
            Arguments = arguments,
            Counts = counts,
            Draws = world.Draws,
            KeyCounts = keyCounts,
            KeyBases = keyBases,
            Kept = kept,
            Slots = slots,
            LateWorkItems = workItems,
            LateDispatch = lateDispatch,
            LightFrustums = lightFrustums,
            LightTexels = lightTexels,
            LightModes = lightModes,
            InstanceCount = (uint)world.InstanceCount,
            DrawCount = (uint)world.DrawCount,
            BatchCount = (uint)batchCount,
            CasterViewCount = (uint)casterViews.Length,
            DepthPyramidLevels = (uint)pyramidLevels,
            DetailTolerance = _settings.DetailTolerance,
            PicturePixelScale = (float)view.Size.Height / Math.Max(view.OutputSize.Height, 1),
            ProxyArguments = proxyArguments,
            ProxyCounts = proxyCounts,
            ProxyTexels = input.Proxies?.Texels ?? GpuBuffer.None,
            GpuViews = casters.GpuViews,
            GpuViewCount = (uint)casters.GpuViewCount,
            ReceiverMasks = masks?.Masks ?? GpuBuffer.None,
            LightClipFromWorld = masks?.ClipFromWorld ?? GpuBuffer.None,
            MaskedViewCount = (uint)maskedCount,
        };

        // Bevy's reset_indirect_batch_sets: the instances counted into each draw, and the draws of each batch of each
        // list, start from none. Building a list's draws counts the draws of each of its batches.
        graph.Clear(keyCounts);
        graph.Clear(counts);

        Span<GpuFrustum> frustums = graph.Upload<GpuFrustum>(frame, lightFrustums, lightViewCount);
        Span<float> texels = graph.Upload<float>(frame, lightTexels, lightViewCount);
        Span<uint> modes = graph.Upload<uint>(frame, lightModes, lightViewCount);
        GpuBuffer constants = graph.GetConstants(frame, DeferredRenderingResources.CullConstants, row);
        graph.Upload(frame, workItems, [0u]);
        graph.Upload(frame, lateDispatch, [new LatePreprocessWorkItemIndirectParameters(0, 1, 1)]);
        if (frame.LacksResource)
            return null;

        // The caster views first, each frustum and each texel size as the caster views give it.
        casterFrustums.CopyTo(frustums);
        casterTexels.CopyTo(texels);
        modes.Clear();
        for (int i = 0; i < casters.Modes.Length; i++)
        {
            modes[i] = (uint)casters.Modes.Span[i];
        }

        // The auxiliary views after them.
        auxiliaryFrustums.CopyTo(frustums[casterViews.Length..]);
        auxiliaryTexels.CopyTo(texels[casterViews.Length..]);

        ReadOnlySpan<Resource> reads =
        [
            constants,
            view.Row,
            world.Instances,
            world.Meshes,
            world.BatchRows,
            input.MeshLevels?.Levels ?? GpuBuffer.None,
            world.Draws,
            input.Proxies?.Texels ?? GpuBuffer.None,
        ];
        uint cullGroups = (uint)((world.InstanceCount + CullGroupSize - 1) / CullGroupSize);

        // One group builds the draws of each batch of a list, and one at least.
        uint batchGroups = (uint)Math.Max(batchCount, 1);

        // The early culling, against the last frame's pyramid: none while it is stale, so that it occludes nothing.
        graph
            .Compute(
                "Cull instances early",
                _cullEarly,
                new GpuConstants(constants.Id, keptPyramid.IsStale ? 0 : pyramid.Id),
                CullStage.Early
            )
            .Reads(reads)
            .Reads(pyramid)
            .Writes(keyCounts, kept, workItems, lateDispatch)
            .Dispatch(cullGroups);
        BuildDraws(reads, GpuBuffer.None, DrawLists.EarlyList, 1, CullStage.Early);

        // The views of the lights are culled once the whole prepass is drawn, after the GPU views are written in
        // the same stage, so that the culling reads the GPU views of this frame.
        GpuBuffer gpuViews = casters.GpuViews;

        // The receivers that the camera sees, marked into each caster view's mask, then each mask's pyramid.
        if (masks is { } receivers)
        {
            GpuConstants receiverHeader = new(receivers.Constants.Id);
            int step = ReceiverPixelStep;
            graph
                .Compute("Mark receivers", _markReceivers, receiverHeader, CullStage.LightViewSetup)
                .Reads(receivers.Constants, receivers.ClipFromWorld, view.Row, view.Depth, gpuViews)
                .Writes(receivers.Masks)
                .DispatchOver((view.Size.Width + step - 1) / step, (view.Size.Height + step - 1) / step);
            graph
                .Compute("Reduce receivers", _reduceReceivers, receiverHeader, CullStage.LightViewSetup)
                .Reads(receivers.Constants)
                .Writes(receivers.Masks)
                .Dispatch((uint)receivers.ViewCount);
        }

        if (lightViewCount > 0)
        {
            graph
                .Compute("Cull light views", _cullLightViews, new GpuConstants(constants.Id), CullStage.LightViewSetup)
                .Reads(reads)
                .Reads(lightFrustums, lightTexels, lightModes, gpuViews)
                .Reads(masks?.Masks ?? GpuBuffer.None, masks?.ClipFromWorld ?? GpuBuffer.None)
                .Writes(keyCounts, kept)
                .Dispatch(cullGroups, (uint)lightViewCount);
            BuildDraws(reads, gpuViews, DrawLists.FirstCasterList, lightViewCount, CullStage.LightViewSetup);
        }

        // Bevy's early_downsample_depth, from the early prepass, then the late culling against it.
        BuildDepthPyramid(
            graph,
            "Downsample depth early",
            view,
            sampler,
            pyramid,
            pyramidLevels,
            CullStage.DepthPyramid
        );
        graph
            .Compute("Cull instances late", _cullLate, new GpuConstants(constants.Id, pyramid.Id), CullStage.Late)
            .Reads(reads)
            .Reads(pyramid, workItems)
            .Writes(keyCounts, kept)
            .DispatchIndirect(lateDispatch, 0);
        graph
            .Compute(
                "Build indirect parameters",
                _buildIndirect,
                new GpuConstants(constants.Id, DrawLists.LateList),
                CullStage.Late
            )
            .Reads(reads)
            .Reads(keyCounts)
            .Writes(arguments, counts, proxyArguments, proxyCounts, keyBases)
            .Dispatch(batchGroups);
        graph
            .Compute("Scatter instances", _scatter, new GpuConstants(constants.Id, DrawLists.LateList), CullStage.Late)
            .Reads(reads)
            .Reads(kept, keyBases, workItems)
            .Writes(slots)
            .DispatchIndirect(lateDispatch, 0);

        // Bevy's late_downsample_depth, from the whole prepass, for the next frame's early culling.
        BuildDepthPyramid(
            graph,
            "Downsample depth late",
            view,
            sampler,
            pyramid,
            pyramidLevels,
            CullStage.NextDepthPyramid
        );

        return new DrawLists
        {
            Arguments = arguments,
            Counts = counts,
            ProxyArguments = proxyArguments,
            ProxyCounts = proxyCounts,
            Proxies = input.Proxies,
            Slots = slots,
            Indices = world.Indices,
            DrawCount = world.DrawCount,
            BatchCount = batchCount,
            FirstAuxiliaryList = DrawLists.FirstCasterList + casterViews.Length,
        };

        // Builds the draws of count lists from first on, after their culling: each key's draw with its kept instances,
        // in batchGroups groups for each list, one for each batch, then each kept instance in its slot. The GPU views
        // tell which lists to skip.
        void BuildDraws(ReadOnlySpan<Resource> read, GpuBuffer views, int first, int count, RenderStage stage)
        {
            graph
                .Compute(
                    "Build indirect parameters",
                    _buildIndirect,
                    new GpuConstants(constants.Id, (uint)first),
                    stage
                )
                .Reads(read)
                .Reads(keyCounts, views)
                .Writes(arguments, counts, proxyArguments, proxyCounts, keyBases)
                .Dispatch(batchGroups, (uint)count);
            graph
                .Compute("Scatter instances", _scatter, new GpuConstants(constants.Id, (uint)first), stage)
                .Reads(read)
                .Reads(kept, keyBases, workItems, views)
                .Writes(slots)
                .Dispatch(cullGroups, (uint)count);
        }
    }

    // Bevy's previous_power_of_two: x rounded down to a power of two.
    private static int GetPreviousPowerOfTwo(int x) => 1 << BitOperations.Log2((uint)x);

    // The buffers of the caster views' receiver masks, with each view's matrix and the constants of their passes; null
    // when no view casts shadows, a shader is not ready or a buffer was not made or sent.
    private ReceiverMasks? GetReceiverMasks(
        in RenderFrame frame,
        RenderGraph graph,
        RenderView view,
        in CasterViews casters,
        ReadOnlySpan<Matrix4x4> casterViews
    )
    {
        if (casterViews.IsEmpty)
            return null;

        if (!graph.IsReady(frame, _markReceivers, _reduceReceivers))
            return null;

        GpuBuffer masks = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.ReceiverMasks,
                (long)casterViews.Length * ReceiverMaskTexels * sizeof(uint)
            )
        );
        GpuBuffer matrices = graph.GetRows(frame, DeferredRenderingResources.CasterViewMatrices, casterViews);
        ReceiverMaskConstants row = new()
        {
            View = view.Row,
            Depth = view.Depth,
            ClipFromWorld = matrices,
            GpuViews = casters.GpuViews,
            GpuViewCount = (uint)casters.GpuViewCount,
            Masks = masks,
            ViewCount = (uint)casterViews.Length,
            PixelStep = ReceiverPixelStep,
        };
        GpuBuffer constants = graph.GetConstants(frame, DeferredRenderingResources.ReceiverMaskConstants, row);
        if (frame.LacksResource)
            return null;

        // The masks start with no receiver; the matrices of the cascades that the GPU fits are replaced by theirs.
        graph.Clear(masks);

        return new ReceiverMasks(masks, matrices, constants, casterViews.Length);
    }

    // Bevy's ViewDepthPyramid::downsample_depth_with_ctx: the depth pyramid of the view's depth, with the
    // least depth of each 2x2 texels.
    // Each level that the shader sees must have sides that are powers of two for a conservative downsample. So it
    // reads the depth as if it were scaled up to sides of the next power of two, and doubled when a side is one
    // already, so the top level loses no precision. Despite the name "single-pass downsampling", it takes two passes,
    // as nothing makes the first pass's writes visible to its other groups.
    private void BuildDepthPyramid(
        RenderGraph graph,
        string name,
        in RenderView view,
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

    // The buffers of the caster views' receiver masks: the masks, each view's matrix and the constants of their
    // passes.
    private readonly record struct ReceiverMasks(
        GpuBuffer Masks,
        GpuBuffer ClipFromWorld,
        GpuBuffer Constants,
        int ViewCount
    );
}

/// <summary>
/// What the culling takes: the view, the world, the views of the lights, the levels of detail of the meshes, the
/// auxiliary views, and the proxies of the meshes.
/// </summary>
internal readonly record struct CullInputs(
    RenderView View,
    GpuWorld World,
    CasterViews? Casters,
    MeshLevels? MeshLevels,
    AuxiliaryViews? Auxiliary,
    MeshProxies? Proxies
);
