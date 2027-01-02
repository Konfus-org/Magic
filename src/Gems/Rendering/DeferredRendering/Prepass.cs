using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Bevy's prepass of a view: the opaque and masked batches, early then late, draw their surfaces
/// into the G-buffer, with their emissive light, and their depth into the view's depth.
/// </summary>
/// <remarks>
/// The source is <c>prepass/</c> (https://github.com/bevyengine/bevy/tree/v0.20.1/crates/bevy_pbr/src/prepass), Bevy
/// v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md). Each batch is one pass of indirect draws, with the draws that
/// the culling kept. Render thread.
/// </remarks>
internal sealed class Prepass(Assets assets, ShaderEntry meshVertex)
{
    private readonly AssetHandle<Shader> _prepass = assets.Find<Shader>("DeferredRendering/Prepass.slang");

    private readonly Dictionary<(ShaderTypeArgument, BatchPhase, bool), (DrawShaders Shaders, string Name)> _shaders =
    [];

    // The shaders of the pass that only clears the prepass targets.
    private readonly DrawShaders _clear = DrawShaders.CreateFullscreen(
        assets,
        "Magic/Core/Output",
        "EncodeOutputPixel"
    ) with
    {
        Depth = DepthMode.Always,
    };

    /// <summary>
    /// Records the prepass of <paramref name="gbuffer"/>'s view, and returns the constants that it read.
    /// </summary>
    /// <remarks>
    /// A batch whose shader is not built is not drawn, and <paramref name="frame"/> is told when the shader failed.
    /// </remarks>
    /// <returns>
    /// No buffer when an ask of the feature failed, which the frame is told.
    /// </returns>
    public GpuBuffer Draw(
        in RenderFrame frame,
        RenderGraph graph,
        in GBuffer gbuffer,
        in GpuWorld world,
        in DrawLists draws,
        ShadingConstants constants
    )
    {
        RenderView view = gbuffer.View;
        GpuBuffer buffer = graph.GetConstants(frame, DeferredRenderingResources.PrepassConstants, constants);
        if (frame.LacksResource)
            return GpuBuffer.None;

        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        GpuConstants header = new(buffer.Id);
        ReadOnlySpan<Resource> reads = [buffer, view.Row, world.Failures, draws.Slots];

        // Early then late, the batches that occlude: the first draw clears its targets, and each draw after it keeps
        // them.
        GpuRenderTargets kept = gbuffer.GetTargets(TargetLoad.Keep);
        bool isCleared = false;
        for (int list = DrawLists.EarlyList; list <= DrawLists.LateList; list++)
        {
            RenderStage stage = list == DrawLists.EarlyList ? DeferredStage.PrepassEarly : DeferredStage.PrepassLate;
            for (int i = 0; i < batches.Length; i++)
            {
                DrawBatch batch = batches[i];
                if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                    continue;

                (DrawShaders shaders, string name) = GetShaders(batch);
                if (!CanDraw(frame, graph, shaders))
                    continue;

                graph
                    .Draw(name, shaders, isCleared ? kept : gbuffer.GetTargets(TargetLoad.Clear), header, stage)
                    .Reads(reads)
                    .Reads(world.Constants)
                    .DrawBatch(draws, list, i, batch);
                isCleared = true;
            }
        }

        // A view that drew nothing that occludes still clears its prepass targets, which the passes after it read: a
        // pass whose targets clear as it begins, and that draws nothing.
        if (!isCleared)
        {
            graph
                .Draw(
                    "Clear G-buffer",
                    _clear,
                    gbuffer.GetTargets(TargetLoad.Clear),
                    new GpuConstants(0),
                    DeferredStage.PrepassEarly
                )
                .DrawTriangle(default);
        }

        return buffer;
    }

    // Whether the shaders are built, so that a batch can draw with them. The frame is told when they failed.
    private static bool CanDraw(in RenderFrame frame, RenderGraph graph, in DrawShaders shaders)
    {
        GpuState state = graph.GetState(shaders.Vertex, shaders.Pixel);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailureKind.Shader, Renderer.MaterialNotDrawn, "its prepass shader did not build.");

        return state.IsUsable;
    }

    // The prepass shaders of a batch, Bevy's prepass pipeline for its phase and its sides, and the name of its pass,
    // which names its material so that the GPU time of each batch shows on its own.
    private (DrawShaders Shaders, string Name) GetShaders(in DrawBatch batch)
    {
        (ShaderTypeArgument, BatchPhase, bool) key = (batch.Material, batch.Phase, batch.IsDoubleSided);
        if (_shaders.TryGetValue(key, out (DrawShaders, string) shaders))
            return shaders;

        ShaderEntry pixel = new()
        {
            Module = _prepass,
            Name = batch.Phase == BatchPhase.Masked ? "DrawMaskedPrepassPixel" : "DrawPrepassPixel",
            Stage = ShaderStage.Pixel,
            TypeArguments = [batch.Material],
        };
        string name = batch.Phase == BatchPhase.Masked ? "Draw masked prepass" : "Draw prepass";
        string material = $" {batch.Material.Type}{(batch.IsDoubleSided ? " two-sided" : string.Empty)}";
        shaders = (
            new DrawShaders(meshVertex, pixel)
            {
                Depth = DepthMode.TestAndWrite,
                Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
            },
            name + material
        );
        _shaders[key] = shaders;

        return shaders;
    }
}
