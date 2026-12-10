using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// The transparency list of a view, ported from Bevy's order-independent transparency: the transmissive and transparent
/// surfaces append their rows to a list for each pixel, and a resolve keeps the two nearest of each pixel as its layers.
/// After the light of the opaque surfaces, each layer is lit and composed over the picture, the far one first.
/// </summary>
/// <remarks>
/// The rows are in one pool for the view, of <see cref="RowsPerPixel"/> rows for each pixel; a fragment past it is
/// dropped and counted, and the log tells the count. A row past the two nearest of its pixel is not drawn. Render
/// thread, but for the read of the counts.
/// </remarks>
internal sealed class Transparency(Assets assets, IGraphicsApi gpu)
{
    /// <summary>
    /// The rows of the pool for each pixel of the view, the user's choice.
    /// </summary>
    private const int RowsPerPixel = 2;

    /// <summary>
    /// The bytes of a row, <c>ROW_BYTES</c> in Core's <c>Shading/Layers.slang</c>.
    /// </summary>
    private const int RowBytes = 32;

    /// <summary>
    /// The pixels across a tile of the resolve, <c>TILE_SIZE</c> in the shader.
    /// </summary>
    private const int TileSize = 8;

    /// <summary>
    /// The bytes of the tiles' buffer before its first list, <c>TILES_START</c> in the shader: the resolve's dispatch,
    /// the draw of each layer, and the copy of the far layer's tiles.
    /// </summary>
    private const int TilesStart = 64;

    /// <summary>
    /// The frames between two reads of the counts.
    /// </summary>
    private const int ReadFrames = 60;

    /// <summary>
    /// The bit of a draw's first instance that names an instance itself, <c>DIRECT_INSTANCE_BIT</c> in
    /// <c>Shading/Mesh.slang</c>.
    /// </summary>
    private const uint DirectInstanceBit = 0x80000000;

    private readonly ShaderEntry _meshVertex = PassShaders.GetEntry(
        assets,
        "Shading/Mesh",
        "DrawMeshVertex",
        ShaderStage.Vertex
    );

    private readonly Handle<Shader> _module = assets.Find<Shader>("Shaders/DeferredRendering/Transparency.slang");

    private readonly ShaderEntry _resolve = PassShaders.GetEntry(
        assets,
        "DeferredRendering/Transparency",
        "ResolveLayers"
    );

    private readonly ShaderEntry _layerCount = PassShaders.GetEntry(
        assets,
        "DeferredRendering/Transparency",
        "DrawLayerCountPixel",
        ShaderStage.Pixel
    );

    private readonly ShaderEntry _copyFarTiles = PassShaders.GetEntry(
        assets,
        "DeferredRendering/Transparency",
        "CopyFarTiles"
    );

    /// <summary>
    /// The shaders that light a layer over the tiles of its list.
    /// </summary>
    private readonly DrawShaders _layerShaders = new(
        PassShaders.GetEntry(assets, "DeferredRendering/Transparency", "DrawLayerTileVertex", ShaderStage.Vertex),
        PassShaders.GetEntry(assets, "DeferredRendering/Transparency", "DrawLayerPixel", ShaderStage.Pixel)
    )
    {
        Cull = CullMode.None,
    };

    private readonly Fullscreen _fullscreen = new(assets, gpu);

    private readonly Dictionary<(ShaderTypeArgument, bool), DrawShaders> _shaders = [];

    private readonly List<uint> _words = [];

    /// <summary>
    /// The size of each view's heads, by the view's index: a new size empties them.
    /// </summary>
    private readonly List<Size> _sizes = [];

    /// <summary>
    /// The layers of each view in this frame, by the view's index, and the tiles' buffer that the compose draws from:
    /// none when nothing appended.
    /// </summary>
    private readonly List<(TransparencyLayers Layers, GpuBuffer Tiles)?> _lists = [];

    /// <summary>
    /// What a pass that reads the layers of each view reads, by the view's index, kept so that a frame makes no new
    /// array: the list's constants, its rows, the touched tiles, the layers and the tiles' counts.
    /// </summary>
    private readonly List<GpuResource[]> _layerReads = [];

    private bool _isReading;

    private uint _droppedLogged;

    /// <summary>
    /// Records the list and the resolve of the view of <paramref name="gbuffer"/>, after its prepass, with the view's
    /// draw constants <paramref name="constants"/>. Shows the layer count in the picture when
    /// <paramref name="isShowingCount"/>.
    /// </summary>
    public Result Draw(
        RenderGraph graph,
        in GBuffer gbuffer,
        in GpuScene scene,
        GpuBuffer constants,
        ReadOnlySpan<GpuResource> reads,
        bool isShowingCount
    )
    {
        RenderView view = gbuffer.View;
        while (_lists.Count <= view.Index)
        {
            _lists.Add(null);
            _layerReads.Add(new GpuResource[5]);
        }

        _lists[view.Index] = null;
        ReadOnlySpan<SceneSortedInstance> instances = scene.SortedInstances.Span;
        if (instances.IsEmpty && !isShowingCount)
            return Result.Success();

        int width = view.Size.Width;
        int height = view.Size.Height;
        int tilesX = (width + TileSize - 1) / TileSize;
        int tiles = tilesX * ((height + TileSize - 1) / TileSize);
        long pixels = (long)width * height;
        Result<GpuBuffer> heads = gpu.GetBuffer(new BufferDescription("Transparency heads", pixels * 4), view.Index);
        Result<GpuBuffer> rows = gpu.GetBuffer(
            new BufferDescription("Transparency rows", pixels * RowsPerPixel * RowBytes),
            view.Index
        );
        Result<GpuBuffer> counters = gpu.GetBuffer(
            new BufferDescription("Transparency counters", 16, BufferUsages.Storage | BufferUsages.Readback),
            view.Index
        );
        Result<GpuBuffer> tileCounts = gpu.GetBuffer(
            new BufferDescription("Transparency tile counts", tiles * 4L),
            view.Index
        );
        Result<GpuBuffer> tileList = gpu.GetBuffer(
            new BufferDescription(
                "Transparency tiles",
                TilesStart + (tiles * 4L * SurfaceImages.TransparentLayers),
                BufferUsages.Storage | BufferUsages.Indirect
            ),
            view.Index
        );
        Result<GpuBuffer> layers = gpu.GetBuffer(
            new BufferDescription("Transparency layers", pixels * SurfaceImages.TransparentLayers * 4),
            view.Index
        );
        Result<GpuBuffer> listConstants = gpu.GetBuffer(
            new BufferDescription("Transparency constants", Marshal.SizeOf<TransparencyConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(heads, rows, counters, tileCounts, tileList, layers, listConstants);
        if (!found.Ok)
            return Result.Failure(found.Error);

        while (_sizes.Count <= view.Index)
        {
            _sizes.Add(Size.Empty);
        }

        if (_sizes[view.Index] != view.Size)
        {
            graph.Clear(heads.Value);
            _sizes[view.Index] = view.Size;
        }

        graph.Clear(counters.Value);
        graph.Clear(tileCounts.Value);
        TransparencyConstants row = new()
        {
            Width = (uint)width,
            Height = (uint)height,
            RowCapacity = (uint)(pixels * RowsPerPixel),
            TilesX = (uint)tilesX,
            Heads = heads.Value.Id,
            Rows = rows.Value.Id,
            Counters = counters.Value.Id,
            TileCounts = tileCounts.Value.Id,
            Tiles = tileList.Value.Id,
            Layers = layers.Value.Id,
        };
        if (
            !graph.Upload(listConstants.Value, [row])
            || !graph.Upload(
                tileList.Value,
                [new UInt4(0, 1, 1, 0), new UInt4(6, 0, 0, 0), new UInt4(6, 0, 0, 0), new UInt4(0, 1, 1, 0)]
            )
        )
            return Result.Failure("the upload ring has no room for the transparency's constants.");

        // What the fragments write: the heads and the rows, the counters, the tiles' counts and the tiles' list.
        ReadOnlySpan<GpuResource> list = [heads.Value, rows.Value, counters.Value, tileCounts.Value, tileList.Value];
        if (!instances.IsEmpty)
        {
            Result appended = Append(graph, view, scene, constants, listConstants.Value, reads, list);
            if (!appended.Ok)
                return appended;

            GpuResource[] layerReads = _layerReads[view.Index];
            layerReads[0] = listConstants.Value;
            layerReads[1] = rows.Value;
            layerReads[2] = tileList.Value;
            layerReads[3] = layers.Value;
            layerReads[4] = tileCounts.Value;
            _lists[view.Index] = (new TransparencyLayers(listConstants.Value, layerReads), tileList.Value);
        }

        graph
            .Compute("Resolve layers", _resolve, new GpuConstants(listConstants.Value.Id), RenderStage.Lighting)
            .Reads(listConstants.Value, rows.Value, tileList.Value)
            .Writes(heads.Value, counters.Value, layers.Value)
            .DispatchIndirect(tileList.Value, 0);
        if (isShowingCount && _fullscreen.Prepare(graph))
        {
            GpuConstants header = new(listConstants.Value.Id);
            graph
                .Draw(
                    "Show layer count",
                    _fullscreen.GetShaders(_layerCount, BlendMode.Opaque),
                    new GpuRenderTargets { Colors = [new GpuTarget { Texture = view.Color }] },
                    header,
                    RenderStage.Resolve
                )
                .Reads(listConstants.Value, tileCounts.Value, layers.Value)
                .DrawIndexed(_fullscreen.Indices, [Fullscreen.GetDraw(new Rectangle(Point.Empty, view.Size), header)]);
        }

        if (view.Index == 0 && view.FrameCount % ReadFrames == 0 && !_isReading)
        {
            _isReading = true;
            graph.ReadBack(counters.Value, RenderStage.Lighting);
            ReadCountsAsync(counters.Value, row.RowCapacity).FireAndForget();
        }

        return Result.Success();
    }

    /// <summary>
    /// The layers of the view of <paramref name="viewIndex"/> in this frame, for a gem that writes an image of
    /// <see cref="SurfaceImages"/>, or none when the view appended nothing.
    /// </summary>
    public TransparencyLayers? GetLayers(int viewIndex) => viewIndex < _lists.Count ? _lists[viewIndex]?.Layers : null;

    /// <summary>
    /// Records the light of the layers of the view, over the opaque surfaces that <paramref name="lit"/> lit: for each
    /// layer, the far one first, a copy of the picture that the layer refracts, then the pass that lights the layer and
    /// composes it over the copy. Nothing when the view appended nothing.
    /// </summary>
    public Result Compose(RenderGraph graph, in RenderView view, in LitSurfaces lit)
    {
        if (
            view.Index >= _lists.Count
            || _lists[view.Index] is not { Layers: TransparencyLayers layers, Tiles: GpuBuffer tiles }
        )
            return Result.Success();

        Result<GpuTexture> background = gpu.GetTransientTexture(
            new TextureDescription(
                "Transmission background",
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination | TextureUsages.Storage
            ),
            view.Index
        );
        Result<GpuSampler> sampler = gpu.GetSampler(Samplers.TrilinearClamp);
        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription("Layer constants", Marshal.SizeOf<DrawConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(background, sampler, buffer);
        if (!found.Ok)
            return Result.Failure(found.Error);

        // The layers refract the picture behind them, with the depth of the opaque surfaces, which no layer writes.
        DrawConstants constants = lit.Constants;
        constants.TransmissionBackground = background.Value.Id;
        constants.TransmissionDepth = view.Depth.Id;
        constants.TransmissionSampler = sampler.Value.Id;
        if (!graph.Upload(buffer.Value, [constants]))
            return Result.Failure("the upload ring has no room for the layers' constants.");

        // Each layer draws the tiles of its list, with the arguments in its row of the tiles' buffer and the 1 of the
        // resolve's dispatch as the count. The far layer's list is empty when no pixel has two layers. After it draws,
        // only its tiles of the background differ from the picture, and only they are copied again.
        GpuRenderTargets targets = new() { Colors = [new GpuTarget { Texture = view.Color }] };
        ShadingImages images = ShadingImages.Read(graph);
        graph.Copy(view.Color, background.Value, RenderStage.Transmissive);
        DrawLayer(graph, lit, layers, tiles, buffer.Value, background.Value, images, view, targets, 1);
        graph
            .Compute(
                "Copy far tiles",
                _copyFarTiles,
                new GpuConstants(layers.Constants.Id, view.Color.Id, background.Value.Id),
                RenderStage.Transmissive
            )
            .Reads(layers.Constants, tiles, view.Color)
            .Writes(background.Value)
            .DispatchIndirect(tiles, 48);
        DrawLayer(graph, lit, layers, tiles, buffer.Value, background.Value, images, view, targets, 0);

        return Result.Success();
    }

    /// <summary>
    /// Records the draw that lights the layer <paramref name="layer"/>, 0 for the nearest, over the tiles of its list.
    /// </summary>
    private void DrawLayer(
        RenderGraph graph,
        in LitSurfaces lit,
        in TransparencyLayers layers,
        GpuBuffer tiles,
        GpuBuffer constants,
        GpuTexture background,
        in ShadingImages images,
        in RenderView view,
        GpuRenderTargets targets,
        uint layer
    )
    {
        GpuConstants header = new(constants.Id, layers.Constants.Id, layer);
        IndirectRange range = new(16 + (layer == 0 ? 0ul : 16ul), 4, 1);
        DrawPass draw = graph
            .Draw(
                layer == 0 ? "Light layer 1" : "Light layer 2",
                _layerShaders,
                targets,
                header,
                RenderStage.Transmissive
            )
            .Reads(lit.Reads.Span)
            .Reads(layers.Reads.Span)
            .Reads(constants, background, view.Depth);
        images.DeclareOn(draw).DrawIndirectCount(tiles, tiles, [range]);
    }

    /// <summary>
    /// Records the draws that append the transmissive and transparent instances to the list: each instance on its own,
    /// in any order, a run of one batch in one pass.
    /// </summary>
    private Result Append(
        RenderGraph graph,
        in RenderView view,
        in GpuScene scene,
        GpuBuffer constants,
        GpuBuffer listConstants,
        ReadOnlySpan<GpuResource> reads,
        ReadOnlySpan<GpuResource> list
    )
    {
        ReadOnlySpan<SceneSortedInstance> instances = scene.SortedInstances.Span;
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        ReadOnlySpan<SceneMesh> meshes = scene.MeshList.Span;

        // The arguments of each draw, then a count for each run of one batch.
        _words.Clear();
        foreach (SceneSortedInstance instance in instances)
        {
            SceneMesh mesh = meshes[instance.Mesh];
            _words.Add((uint)mesh.IndexCount);
            _words.Add(1);
            _words.Add((uint)mesh.FirstIndex);
            _words.Add(unchecked((uint)mesh.VertexOffset));
            _words.Add((uint)instance.Row | DirectInstanceBit);
        }

        int countsStart = _words.Count;
        int length = 0;
        for (int i = 0; i < instances.Length; i++)
        {
            length++;
            if (i + 1 == instances.Length || instances[i + 1].Batch != instances[i].Batch)
            {
                _words.Add((uint)length);
                length = 0;
            }
        }

        Result<GpuBuffer> draws = gpu.GetBuffer(
            new BufferDescription(
                "Transparency draws",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_words.Count * sizeof(uint), 256)),
                BufferUsages.Storage | BufferUsages.Indirect
            ),
            view.Index
        );
        if (!draws.Ok)
            return Result.Failure(draws.Error);

        GpuBuffer arguments = draws.Value;
        if (!graph.Upload(arguments, CollectionsMarshal.AsSpan(_words)))
            return Result.Failure("the upload ring has no room for the transparency's draws.");

        // A pass for each run, from the counts above.
        GpuConstants header = new(constants.Id, listConstants.Id);
        GpuRenderTargets targets = new() { Depth = new GpuTarget { Texture = view.Depth } };
        int first = 0;
        for (int run = countsStart; run < _words.Count; run++)
        {
            uint count = _words[run];
            SceneBatch batch = batches[instances[first].Batch];
            IndirectRange range = new((ulong)first * DrawLists.ArgumentBytes, (ulong)run * sizeof(uint), count);
            graph
                .Draw("Append transparency", GetShaders(batch), targets, header, RenderStage.Lighting)
                .Reads(reads)
                .Reads(listConstants)
                .Writes(list)
                .DrawIndexedIndirectCount(scene.Indices, arguments, arguments, [range]);
            first += (int)count;
        }

        return Result.Success();
    }

    /// <summary>
    /// The shaders that append a batch's fragments: they test the opaque depth, write none, and draw both sides of a
    /// two-sided material.
    /// </summary>
    private DrawShaders GetShaders(in SceneBatch batch)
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
        shaders = new DrawShaders(_meshVertex, pixel)
        {
            Depth = DepthMode.Test,
            Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
        };
        _shaders[key] = shaders;

        return shaders;
    }

    /// <summary>
    /// Reads the counts of the first view's list after the GPU finishes the frame, and logs the fragments that the
    /// pool dropped when they change.
    /// </summary>
    private async Task ReadCountsAsync(GpuBuffer counters, uint capacity)
    {
        try
        {
            Result<ReadOnlyMemory<byte>> read = await gpu.ReadBackAsync(counters, 0, 12, CancellationToken.None)
                .ConfigureAwait(false);
            if (!read.Ok)
                return;

            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(read.Value.Span);
            uint dropped = words[1];
            if (dropped != 0 && dropped != _droppedLogged)
            {
                Log.Warn(
                    $"The transparency list dropped {dropped} fragments in a frame: its pool of {capacity} rows was full. The most rows at one pixel were {words[2]}."
                );
            }

            _droppedLogged = dropped;
        }
        finally
        {
            Volatile.Write(ref _isReading, false);
        }
    }
}
