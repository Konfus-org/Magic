using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// Bevy's prepass of a view: the opaque and masked batches, early then late, draw their surfaces
/// into the G-buffer, their depth into the view's depth and their emissive light into the view's picture.
/// </summary>
/// <remarks>
/// Each batch is one pass of indirect draws, with the draws that the culling kept. Render thread.
/// </remarks>
internal sealed class Prepass(Assets assets, IGraphicsApi gpu, Transparency transparency)
{
    private readonly ShaderEntry _meshVertex = PassShaders.GetEntry(
        assets,
        "Shading/Mesh",
        "DrawMeshVertex",
        ShaderStage.Vertex
    );

    private readonly Handle<Shader> _prepass = assets.Find<Shader>("Shaders/DeferredRendering/Prepass.slang");

    private readonly Dictionary<(ShaderTypeArgument, BatchPhase, bool), (DrawShaders Shaders, string Name)> _shaders =
    [];

    private readonly Clears _clears = new(assets, gpu);

    /// <summary>
    /// Records the prepass of <paramref name="gbuffer"/>'s view, and returns the constants that it read.
    /// </summary>
    public Result<GpuBuffer> Draw(
        RenderGraph graph,
        in GBuffer gbuffer,
        in GpuScene scene,
        in DrawLists draws,
        DrawConstants constants,
        bool isShowingLayerCount
    )
    {
        RenderView view = gbuffer.View;
        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription("Prepass constants", Marshal.SizeOf<DrawConstants>()),
            view.Index
        );
        if (!buffer.Ok)
            return Result.Failure(buffer.Error);

        if (!graph.Upload(buffer.Value, [constants]))
            return Result.Failure("the upload ring has no room for the prepass's constants.");

        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        GpuConstants header = new(buffer.Value.Id);
        ReadOnlySpan<GpuResource> reads =
        [
            buffer.Value,
            view.Row,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            scene.Failures,
            draws.Slots,
        ];

        // Early then late, the batches that occlude: the first draw clears its targets.
        TargetLoad load = TargetLoad.Clear;
        for (int list = DrawLists.EarlyList; list <= DrawLists.LateList; list++)
        {
            RenderStage stage = list == DrawLists.EarlyList ? RenderStage.PrepassEarly : RenderStage.PrepassLate;
            for (int i = 0; i < batches.Length; i++)
            {
                SceneBatch batch = batches[i];
                if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                    continue;

                (DrawShaders shaders, string name) = GetShaders(batch);
                graph
                    .Draw(name, shaders, gbuffer.GetTargets(load), header, stage)
                    .Reads(reads)
                    .DrawIndexedIndirectCount(
                        draws.Indices,
                        draws.Arguments,
                        draws.Counts,
                        [draws.GetRange(list, i, batch)]
                    );
                load = TargetLoad.Keep;
            }
        }

        // A view with nothing that occludes still clears its prepass targets and its picture, which the passes after it
        // read.
        if (load == TargetLoad.Clear)
            _clears.Clear(graph, gbuffer.GetTargets(TargetLoad.Clear), RenderStage.PrepassEarly);

        // The transmissive and transparent surfaces in front of the depth that the prepass drew, as layers.
        Result layers = transparency.Draw(graph, gbuffer, scene, buffer.Value, reads, isShowingLayerCount);
        if (!layers.Ok)
            return Result.Failure(layers.Error);

        return buffer;
    }

    /// <summary>
    /// The prepass shaders of a batch, Bevy's prepass pipeline for its phase and its sides, and the name of its pass,
    /// which names its material so that the GPU time of each batch shows on its own.
    /// </summary>
    private (DrawShaders Shaders, string Name) GetShaders(in SceneBatch batch)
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
        string phase = batch.Phase == BatchPhase.Masked ? " masked" : string.Empty;
        string material = $" {batch.Material.Type}{(batch.IsDoubleSided ? " two-sided" : string.Empty)}";
        shaders = (
            new DrawShaders(_meshVertex, pixel)
            {
                Depth = DepthMode.TestAndWrite,
                Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
            },
            "Prepass" + phase + material
        );
        _shaders[key] = shaders;

        return shaders;
    }
}
