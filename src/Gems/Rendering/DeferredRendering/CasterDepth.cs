using System.Drawing;
using System.Runtime.InteropServices;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Draws the depth of one list of casters that the culling kept into a depth target, as a shadow map needs: each batch
/// that casts shadows with its material's depth, then the proxies of the casters, as their shaders cut them out
/// (<see cref="DrawLists.Proxies"/>). A target with no caster is cleared with no draw.
/// </summary>
/// <remarks>
/// Its passes are in <see cref="CullStage.LightViews"/>. Call <see cref="FindFailedShaders"/> one time in a step
/// before its draws. Render thread.
/// </remarks>
public sealed class CasterDepth(Assets assets)
{
    private readonly DepthShaders _shaders = new(
        assets,
        ShaderEntry.Create(assets, "Magic/Shading/Mesh", "DrawMeshVertex", ShaderStage.Vertex)
    );

    private readonly List<IndirectRange> _proxyRanges = [];

    /// <summary>
    /// Whether the depth shader of each batch of the world failed, by the index of the batch, as
    /// <see cref="FindFailedShaders"/> found it.
    /// </summary>
    private readonly List<bool> _isFailed = [];

    /// <summary>
    /// Whether the depth shaders of the proxies failed, as <see cref="FindFailedShaders"/> found it.
    /// </summary>
    private bool _isProxyFailed;

    /// <summary>
    /// Whether a batch of <paramref name="world"/> casts shadows: without one, no shadow map has a caster.
    /// </summary>
    public static bool HasCasters(GpuWorld world)
    {
        foreach (DrawBatch batch in world.Batches.Span)
        {
            if (batch.CastsShadows)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The description of a square depth target of <paramref name="size"/> texels on an edge, which <see cref="Draw"/>
    /// draws into and a shadow pass samples.
    /// </summary>
    public static TextureDescription CreateTarget(ResourceHandle<GpuTexture> id, int size) =>
        new(id, size, size, GpuFormat.D32Sfloat, TextureUsages.DepthTarget | TextureUsages.Sampled);

    /// <summary>
    /// Finds each batch of <paramref name="world"/> whose depth shader failed, and tells <paramref name="frame"/> that it
    /// casts no shadow, and whether the depth shaders of the proxies of <paramref name="draws"/> failed.
    /// </summary>
    /// <remarks>
    /// A shader that failed does not build again. <see cref="Draw"/> records no pass for it, so that a map that
    /// outlasts the frame does not wait for a pass that the frame leaves out each time.
    /// </remarks>
    public void FindFailedShaders(in RenderFrame frame, RenderGraph graph, GpuWorld world, in DrawLists draws)
    {
        _isFailed.Clear();
        foreach (DrawBatch batch in world.Batches.Span)
        {
            bool isFailed = batch.CastsShadows && IsFailed(graph, GetShaders(batch, false));
            _isFailed.Add(isFailed);
            if (isFailed)
            {
                frame.Fail(
                    RenderFailure.Shader,
                    "A material casts no shadow",
                    "the depth shader of a material was not built."
                );
            }
        }

        _isProxyFailed =
            draws.Proxies is { } proxies && graph.GetState(proxies.Vertex, proxies.DepthPixel) == GpuState.Failed;
    }

    /// <summary>
    /// Draws list <paramref name="list"/> of <paramref name="draws"/> into <paramref name="target"/>: each batch that
    /// casts shadows with its material's depth, the first clearing the target, then the proxies of the casters in one
    /// pass over the proxy draws of the batches that cast shadows.
    /// </summary>
    /// <param name="graph">The graph of the frame.</param>
    /// <param name="world">The world, whose batches the list draws.</param>
    /// <param name="draws">The lists of the culling.</param>
    /// <param name="list">The list to draw, from <see cref="DrawLists.FirstCasterList"/> on.</param>
    /// <param name="target">The depth target.</param>
    /// <param name="drawConstants">The <see cref="DrawConstants"/> of the draws.</param>
    /// <param name="viewRow">The view row that <paramref name="drawConstants"/> names.</param>
    /// <param name="isDepthClamped">Whether the draws clamp their depth (<see cref="DrawShaders.DepthClamp"/>).</param>
    /// <param name="isTargetCleared">Whether an earlier pass of the frame cleared <paramref name="target"/>. Else the
    /// first pass clears it.</param>
    public void Draw(
        RenderGraph graph,
        GpuWorld world,
        in DrawLists draws,
        int list,
        GpuTexture target,
        GpuBuffer drawConstants,
        GpuBuffer viewRow,
        bool isDepthClamped,
        bool isTargetCleared
    )
    {
        ReadOnlySpan<Resource> reads = [drawConstants, viewRow, draws.Slots];
        GpuConstants header = new(drawConstants.Id);
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        bool isCleared = isTargetCleared;
        for (int i = 0; i < batches.Length; i++)
        {
            DrawBatch batch = batches[i];
            if (!batch.CastsShadows || _isFailed[i])
                continue;

            TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isCleared = true;
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Shadow map masked" : "Shadow map",
                    GetShaders(batch, isDepthClamped),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = target, Load = load },
                    },
                    header,
                    CullStage.LightViews
                )
                .Reads(reads)
                .Reads(world.Constants)
                .DrawBatch(draws, list, i, batch);
        }

        _proxyRanges.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            if (batches[i].CastsShadows && batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                _proxyRanges.Add(draws.GetProxyRange(list, i));
        }

        if (draws.Proxies is { } proxies && !_isProxyFailed && _proxyRanges.Count > 0)
        {
            DrawShaders shaders = new(proxies.Vertex, proxies.DepthPixel)
            {
                Depth = DepthMode.TestAndWrite,
                Cull = CullMode.None,
                DepthClamp = isDepthClamped,
            };
            graph
                .Draw(
                    "Shadow map proxies",
                    shaders,
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget
                        {
                            Texture = target,
                            Load = isCleared ? TargetLoad.Keep : TargetLoad.Clear,
                        },
                    },
                    new GpuConstants(drawConstants.Id, proxies.Table.Id),
                    CullStage.LightViews
                )
                .Reads(reads)
                .Reads(world.Constants)
                .Reads(proxies.Table)
                .DrawIndirectCount(draws.ProxyArguments, draws.ProxyCounts, CollectionsMarshal.AsSpan(_proxyRanges));
            isCleared = true;
        }

        // A target with no caster is cleared with no draw, so that it shows no shadow and a kept map is not stale.
        if (!isCleared)
        {
            graph
                .Draw(
                    "Shadow map empty",
                    GetShaders(default, isDepthClamped),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = target, Load = TargetLoad.Clear },
                    },
                    header,
                    CullStage.LightViews
                )
                .DrawTriangle(Rectangle.Empty);
        }
    }

    private static bool IsFailed(RenderGraph graph, in DrawShaders shaders) =>
        graph.GetState(shaders.Vertex, shaders.Pixel) == GpuState.Failed;

    /// <summary>
    /// The shaders of a batch's depth draws: Bevy's shadow pipeline, which culls as the material's prepass does. Only
    /// a masked batch evaluates its material, to cut out its shadow; the others share one pixel stage that does
    /// nothing. A view of the sun clamps its depth, as Bevy's <c>UNCLIPPED_DEPTH_ORTHO</c> where the GPU has it, so
    /// that what is nearer to the light than a view's near plane still casts. Bevy's emulation clamps each vertex,
    /// and the depth inside a large triangle then runs behind it: a roof's ridge in front of the near plane fell
    /// behind the logs under its eave, and the sun lit them through it.
    /// </summary>
    private DrawShaders GetShaders(in DrawBatch batch, bool isDepthClamped) =>
        _shaders.Get(batch, batch.IsDoubleSided ? CullMode.None : CullMode.Back, isDepthClamped);
}
