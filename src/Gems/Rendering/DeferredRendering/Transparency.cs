using System.Drawing;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// The transparency list of a view, ported from Bevy's order-independent transparency: the transmissive and transparent
/// surfaces append their rows to a list for each pixel, and a resolve keeps the two nearest of each pixel as its
/// layers.
/// </summary>
/// <remarks>
/// <para>
/// The source is <c>bevy_core_pipeline/src/oit</c>
/// (https://github.com/bevyengine/bevy/tree/v0.20.1/crates/bevy_core_pipeline/src/oit), Bevy v0.20.1, MIT or Apache-2.0
/// (THIRD-PARTY-NOTICES.md).
/// </para>
/// <para>
/// After the light of the opaque surfaces, each layer is lit and composed over the picture, the far one first. The rows
/// are in one pool for the view, of <see cref="RowsPerPixel"/> rows for each pixel; a fragment past it is dropped and
/// counted, and the log tells the count. A row past the two nearest of its pixel is not drawn. Render thread, but for
/// the read of the counts.
/// </para>
/// </remarks>
internal sealed class Transparency(Assets assets, ShaderEntry meshVertex, Log log)
{
    // The rows of the pool for each pixel of the view. The pool has a fixed size for the view, as Bevy's linked list of
    // order-independent transparency (bevy_core_pipeline/src/oit/mod.rs, fragments_per_pixel_average):
    // with RowBytes, about 133 MB at 1920x1080 and 530 MB at 3840x2160. A pool sized from the measured
    // need would get the measure frames late, so glass would be missing for some frames each time the need grows.
    // Magic: 2 rows for each pixel, where Bevy's default is 4 fragments.
    private const int RowsPerPixel = 2;

    // The bytes of a row, ROW_BYTES in DeferredRendering/Layers.slang.
    private const int RowBytes = 32;

    // The pixels across a tile of the resolve, TILE_SIZE in the shader.
    private const int TileSize = 8;

    // The bytes of the tiles' buffer before its first list, TILES_START in the shader: the resolve's dispatch,
    // the draw of each layer, and the copy of the far layer's tiles.
    private const int TilesStart = 64;

    // The frames between two reads of the counts.
    private const int ReadFrames = 60;

    private readonly AssetHandle<Shader> _module = assets.Find<Shader>("DeferredRendering/Transparency.slang");

    private readonly ShaderEntry _resolve = ShaderEntry.Create(
        assets,
        "DeferredRendering/Transparency",
        "ResolveLayers"
    );

    private readonly DrawShaders _layerCount = DrawShaders.CreateFullscreen(
        assets,
        "DeferredRendering/Transparency",
        "DrawLayerCountPixel"
    );

    private readonly ShaderEntry _copyFarTiles = ShaderEntry.Create(
        assets,
        "DeferredRendering/Transparency",
        "CopyFarTiles"
    );

    // The shaders that light a layer over the tiles of its list.
    private readonly DrawShaders _layerShaders = new(
        ShaderEntry.Create(assets, "DeferredRendering/Transparency", "DrawLayerTileVertex", ShaderStage.Vertex),
        ShaderEntry.Create(assets, "DeferredRendering/Transparency", "DrawLayerPixel", ShaderStage.Pixel)
    )
    {
        Cull = CullMode.None,
    };

    private readonly Dictionary<(ShaderTypeArgument, bool), DrawShaders> _shaders = [];

    // What each view keeps of its list from frame to frame, by the view's index.
    private readonly List<ViewState> _views = [];

    /// <summary>
    /// Records the list and the resolve of the view of <paramref name="gbuffer"/>, after its prepass, with the
    /// constants that the prepass read and the draws <paramref name="draws"/> that the culling kept.
    /// </summary>
    /// <remarks>
    /// Shows the layer count in the picture when its debug view shows. The view makes no list while a shader of the
    /// list is not built. A batch whose shader is not built appends nothing. <paramref name="frame"/> is told when a
    /// shader failed.
    /// </remarks>
    /// <returns>
    /// The G-buffer with the layers that the view appended, or none when a buffer of the list was not made or not
    /// sent, which the frame is told.
    /// </returns>
    public GBuffer? Draw(
        in RenderFrame frame,
        RenderGraph graph,
        in GBuffer gbuffer,
        in GpuWorld world,
        in DrawLists draws
    )
    {
        RenderView view = gbuffer.View;
        ViewState viewState = GetState(view.Index);
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        bool isShowingCount = frame.DebugView == DeferredDebugViews.LayerCount;
        bool hasBatch = false;
        foreach (DrawBatch batch in batches)
        {
            hasBatch |= batch.Phase is BatchPhase.Transmissive or BatchPhase.Transparent;
        }

        if (!hasBatch && !isShowingCount)
            return gbuffer;

        // The resolve fills the layers and empties the heads, and the compose draws the layers. Without one of them
        // the list is not recorded, so no pass reads layers that the resolve did not fill.
        if (!graph.IsReady(frame, _resolve, _copyFarTiles, _layerShaders.Vertex, _layerShaders.Pixel))
            return gbuffer;

        int width = view.Size.Width;
        int height = view.Size.Height;
        int tilesX = (width + TileSize - 1) / TileSize;
        int tiles = tilesX * ((height + TileSize - 1) / TileSize);
        long pixels = (long)width * height;
        // The resolve empties the heads, so heads that stay hold no list in the next frame. New heads, such as after
        // frames in which the view made no list and the heads were given back, hold no zeros: the list clears them.
        Kept<GpuBuffer> keptHeads = graph.GetKept(
            frame,
            new BufferDescription(DeferredRenderingResources.TransparencyHeads, pixels * 4),
            view.Size
        );
        GpuBuffer heads = keptHeads.Resource;
        GpuBuffer rows = graph.GetBuffer(
            frame,
            new BufferDescription(DeferredRenderingResources.TransparencyRows, pixels * RowsPerPixel * RowBytes)
        );
        GpuBuffer counters = graph.GetBuffer(
            frame,
            new BufferDescription(
                DeferredRenderingResources.TransparencyCounters,
                16,
                BufferUsages.Storage | BufferUsages.Readback
            )
        );
        GpuBuffer tileCounts = graph.GetBuffer(
            frame,
            new BufferDescription(DeferredRenderingResources.TransparencyTileCounts, tiles * 4L)
        );
        GpuBuffer tileList = graph.GetBuffer(
            frame,
            new BufferDescription(
                DeferredRenderingResources.TransparencyTiles,
                TilesStart + (tiles * 4L * SurfaceImages.TransparentLayers),
                BufferUsages.Storage | BufferUsages.Indirect
            )
        );
        GpuBuffer layers = graph.GetBuffer(
            frame,
            new BufferDescription(
                DeferredRenderingResources.TransparencyLayers,
                pixels * SurfaceImages.TransparentLayers * 4
            )
        );
        TransparencyConstants row = new()
        {
            Width = (uint)width,
            Height = (uint)height,
            RowCapacity = (uint)(pixels * RowsPerPixel),
            TilesX = (uint)tilesX,
            Heads = heads,
            Rows = rows,
            Counters = counters,
            TileCounts = tileCounts,
            Tiles = tileList,
            Layers = layers,
        };
        GpuBuffer listConstants = graph.GetConstants(frame, DeferredRenderingResources.TransparencyConstants, row);
        graph.Upload(
            frame,
            tileList,
            [new UInt4(0, 1, 1, 0), new UInt4(6, 0, 0, 0), new UInt4(6, 0, 0, 0), new UInt4(0, 1, 1, 0)]
        );
        if (frame.LacksResource)
            return null;

        if (keptHeads.IsStale)
            graph.Clear(heads);

        graph.Clear(counters);
        graph.Clear(tileCounts);

        // The transmissive and transparent batches append their surfaces to the list: one pass for each batch, with
        // the draws of the late list, which hold the batch's instances that the culling kept. The list has no order,
        // so the batches draw in any order. The fragments write the heads and the rows, the counters, the tiles'
        // counts and the tiles' list.
        GpuConstants appendHeader = new(gbuffer.Constants.Id, listConstants.Id);
        GpuRenderTargets depthOnly = new() { Depth = new GpuTarget { Texture = gbuffer.Depth } };
        for (int i = 0; i < batches.Length; i++)
        {
            DrawBatch batch = batches[i];
            if (batch.Phase is not (BatchPhase.Transmissive or BatchPhase.Transparent))
                continue;

            DrawShaders shaders = GetShaders(batch);
            GpuState state = graph.GetState(shaders.Vertex, shaders.Pixel);
            if (state == GpuState.Failed)
                frame.Fail(
                    RenderFailureKind.Shader,
                    Renderer.MaterialNotDrawn,
                    "its transparency shader did not build."
                );

            if (!state.IsUsable)
                continue;

            graph
                .Draw("Draw transparency", shaders, depthOnly, appendHeader, DeferredStage.Lighting)
                .Reads(gbuffer.Constants, view.Row, world.Failures, draws.Slots)
                .Reads(world.Constants)
                .Reads(listConstants)
                .Writes(heads, rows, counters, tileCounts, tileList)
                .DrawBatch(draws, DrawLists.LateList, i, batch);
        }

        graph
            .Compute("Resolve layers", _resolve, new GpuConstants(listConstants.Id), DeferredStage.Lighting)
            .Reads(listConstants, rows)
            .Writes(heads, counters, layers, tileList)
            .DispatchIndirect(tileList, 0);

        // What a pass that reads the layers reads, from here on: the passes before this line write them.
        graph.Link(listConstants, rows, tileList, layers, tileCounts);
        if (isShowingCount && graph.IsReady(frame, _layerCount.Vertex, _layerCount.Pixel))
        {
            GpuConstants header = new(listConstants.Id);
            graph
                .Draw(
                    "Draw layer count",
                    _layerCount,
                    new GpuRenderTargets { Colors = gbuffer.FinalTargets },
                    header,
                    DeferredStage.Resolve
                )
                .Reads(listConstants, tileCounts, layers)
                .DrawTriangle(new Rectangle(Point.Empty, view.Size));
        }

        // Told here and not by the read, so that a read that the end of the run stops tells nothing.
        if (Volatile.Read(ref viewState.ReadError) is { } error)
            frame.Fail(RenderFailureKind.Resource, "The dropped transparency was not counted", error);

        if (view.FrameIndex % ReadFrames == 0 && !Volatile.Read(ref viewState.IsReading))
        {
            Volatile.Write(ref viewState.IsReading, true);
            graph.ReadBack(counters, DeferredStage.Lighting);
            ReadCountsAsync(graph, counters, row.RowCapacity, view.Index, viewState, log).FireAndForget(log);
        }

        return hasBatch ? gbuffer with { Layers = listConstants, LayerTiles = tileList } : gbuffer;
    }

    /// <summary>
    /// Records the light of the layers of the view, over the opaque surfaces that <paramref name="lit"/> lit: for each
    /// layer, the far one first, a copy of the picture that the layer refracts, then the pass that lights the layer and
    /// composes it over the copy.
    /// </summary>
    /// <remarks>
    /// It records nothing when the view appended nothing, or when what it reads or writes is not made, which
    /// <paramref name="frame"/> is told.
    /// </remarks>
    public void Compose(in RenderFrame frame, RenderGraph graph, in GBuffer gbuffer, in LitSurfaces lit)
    {
        RenderView view = gbuffer.View;
        GpuBuffer layers = gbuffer.Layers;
        GpuBuffer tiles = gbuffer.LayerTiles;
        if (tiles.IsNone)
            return;

        // The layers refract the picture behind them, with the depth of the opaque surfaces, which no layer writes.
        GpuTexture background = graph.GetTexture(
            frame,
            new TextureDescription(
                DeferredRenderingResources.TransmissionBackground,
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination | TextureUsages.Storage
            )
        );
        ShadingConstants constants = lit.Constants;
        constants.TransmissionBackground = background;
        constants.TransmissionDepth = gbuffer.Depth;
        constants.TransmissionSampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        GpuBuffer buffer = graph.GetConstants(frame, DeferredRenderingResources.LayerConstants, constants);
        if (frame.LacksResource)
            return;

        // Each layer draws the tiles of its list, the far layer first, with the arguments in its row of the tiles'
        // buffer and the 1 of the resolve's dispatch as the count. The far layer's list is empty when no pixel has two
        // layers. After it draws, only its tiles of the background differ from the picture, and only they are copied
        // again.
        GpuRenderTargets targets = new() { Colors = gbuffer.FinalTargets };
        ShadingImages images = ShadingImages.Read(frame, graph);
        graph.Copy(gbuffer.Final, background, DeferredStage.Transmissive);
        for (int layer = 1; layer >= 0; layer--)
        {
            DrawPass draw = graph
                .Draw(
                    layer == 0 ? "Light layer 1" : "Light layer 2",
                    _layerShaders,
                    targets,
                    new GpuConstants(buffer.Id, layers.Id, (uint)layer),
                    DeferredStage.Transmissive
                )
                .Reads(lit.Shading, layers, buffer, background, gbuffer.Depth);
            images.DeclareOn(draw).DrawIndirectCount(tiles, tiles, [new IndirectRange(layer == 0 ? 16ul : 32ul, 4, 1)]);
            if (layer == 0)
                continue;

            graph
                .Compute(
                    "Copy far tiles",
                    _copyFarTiles,
                    new GpuConstants(layers.Id, gbuffer.Final.Id, background.Id),
                    DeferredStage.Transmissive
                )
                .Reads(layers, tiles, gbuffer.Final)
                .Writes(background)
                .DispatchIndirect(tiles, 48);
        }
    }

    // Reads the counts of the list of the view view after the GPU finishes the frame, and logs the
    // fragments that the pool dropped when they change.
    private static async Task ReadCountsAsync(
        RenderGraph graph,
        GpuBuffer counters,
        uint capacity,
        int view,
        ViewState state,
        Log log
    )
    {
        try
        {
            Result<ReadOnlyMemory<byte>> read = await graph
                .ReadBackAsync(counters, 0, 12, CancellationToken.None)
                .ConfigureAwait(false);
            Volatile.Write(ref state.ReadError, read.Ok ? null : read.Error);
            if (!read.Ok)
                return;

            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(read.Value.Span);
            uint dropped = words[1];
            if (dropped != 0 && dropped != state.DroppedLogged)
            {
                log.Warn(
                    $"The transparency list of view {view} dropped {dropped} fragments in a frame: its pool of {capacity} rows was full. The most rows at one pixel were {words[2]}."
                );
            }

            state.DroppedLogged = dropped;
        }
        finally
        {
            Volatile.Write(ref state.IsReading, false);
        }
    }

    // The shaders that append a batch's fragments: they test the opaque depth, write none, and draw both sides of a
    // two-sided material.
    private DrawShaders GetShaders(in DrawBatch batch)
    {
        (ShaderTypeArgument, bool) key = (batch.Material, batch.IsDoubleSided);
        if (_shaders.TryGetValue(key, out DrawShaders shaders))
            return shaders;

        ShaderEntry pixel = new()
        {
            Module = _module,
            Name = "DrawTransparencyPixel",
            Stage = ShaderStage.Pixel,
            TypeArguments = [batch.Material],
        };
        shaders = new DrawShaders(meshVertex, pixel)
        {
            Depth = DepthMode.Test,
            Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
        };
        _shaders[key] = shaders;

        return shaders;
    }

    private ViewState GetState(int view)
    {
        while (_views.Count <= view)
        {
            _views.Add(new ViewState());
        }

        return _views[view];
    }

    // What a view keeps of its list from frame to frame.
    private sealed class ViewState
    {
        // Whether a read of the counts is not done yet. The render thread sets it and the thread that ends the read
        // clears it, so each of them reads and writes it with Volatile.
        public bool IsReading;

        // Why the last read of the counts failed, or null. The thread that ends the read sets it and the render thread
        // reads it, so each of them uses Volatile.
        public string? ReadError;

        // The dropped fragments of the last read. Only the task of the read uses it, one at a time.
        public uint DroppedLogged;
    }
}
