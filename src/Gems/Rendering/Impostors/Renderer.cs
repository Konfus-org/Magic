using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Impostors;

/// <summary>
/// The octahedral impostors of the meshes that many instances draw: a far instance draws as a quad that shows a baked
/// view of its mesh.
/// </summary>
/// <remarks>
/// <para>
/// The method is that of Godot-Octahedral-Impostors (https://github.com/wojtekpil/Godot-Octahedral-Impostors, commit
/// 6e3bb2c6f8ff67c91ae68d56da30334bd48be7e4, wojtekpil and K. S. Ernest (iFire) Lee, MIT, THIRD-PARTY-NOTICES.md): each
/// such mesh gets atlases of its views from a grid over the whole sphere, and the quad of an instance shows the view of
/// the grid nearest its camera.
/// </para>
/// <para>
/// The plugin bakes in Godot's editor and saves the atlases. Here the step bakes a mesh's atlases on the GPU when its
/// count of instances first reaches <see cref="ImpostorsSettings.MinInstances"/>, one mesh a frame, and keeps them
/// while the mesh's model is on the GPU. The culling then sends an instance to its impostor when its bounding sphere is
/// small enough on screen for the texels of a view of the atlas. The bake uses the material of the mesh's first
/// instance, so the impostor of a mesh that two materials draw shows that one material.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // The views across the grid. impostor_baker.gd's default frames_root_number is 16. The camera reads one view, and
    // a light's map the view nearest the light, so 8 views give each view twice the texels in the same atlas.
    private const int Frames = 8;

    // The texels along each side of one view of an atlas. The culling compares the pixels across an instance's
    // bounding sphere with this, to pick the instances that draw as their impostor.
    // An instance switches to its impostor where a texel of a view covers one pixel, so this also sets the switch:
    // 512 pixels across. Over 8 views, 512 texels make an atlas of 4096 texels, the size of Godot-Octahedral-Impostors'
    // default atlas (256 texels over 16 views): three such atlases of a mesh take 256 MB of device memory with
    // their mips.
    private const int FrameTexels = 512;

    // The texels along each side of an atlas.
    private const int AtlasTexels = Frames * FrameTexels;

    private readonly ImpostorsSettings _settings;

    private readonly ShaderEntry _bakeVertex;

    private readonly ShaderEntry _bakePixel;

    private readonly ShaderEntry _drawVertex;

    private readonly ShaderEntry _prepassPixel;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _encodeBc3;

    private readonly ShaderEntry _encodeBc4;

    private readonly ShaderEntry _encodeBc5;

    private readonly ShaderEntry _mip;

    // The impostor row of each mesh, by the index of the mesh.
    private readonly List<GpuImpostor> _rows = [];

    // What asks for the atlases of each mesh that has them, by the index of the mesh.
    private readonly Dictionary<int, AtlasDescriptions> _atlases = [];

    // The atlases of this frame, which each pass that draws an impostor reads.
    private readonly List<Resource> _reads = [];

    // The impostor draw of each opaque and masked batch of one list of a view.
    private readonly List<IndirectRange> _ranges = [];

    // Counts the changes of _rows: a bake ended, a mesh came or left, or atlases were lost. The buffers
    // of the rows are made from it, so a change sends the rows again.
    private int _rowsVersion;

    internal Renderer(ImpostorsSettings settings, Assets assets)
    {
        _settings = settings;
        _bakeVertex = ShaderEntry.Create(assets, "Impostors/Bake", "BakeImpostorVertex", ShaderStage.Vertex);
        _bakePixel = ShaderEntry.Create(assets, "Impostors/Bake", "BakeImpostorPixel", ShaderStage.Pixel);
        _drawVertex = ShaderEntry.Create(assets, "Impostors/Draw", "DrawImpostorVertex", ShaderStage.Vertex);
        _prepassPixel = ShaderEntry.Create(assets, "Impostors/Draw", "DrawImpostorPrepassPixel", ShaderStage.Pixel);
        _depthPixel = ShaderEntry.Create(assets, "Impostors/Draw", "DrawImpostorDepthPixel", ShaderStage.Pixel);
        _encodeBc3 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc3");
        _encodeBc4 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc4");
        _encodeBc5 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc5");
        _mip = ShaderEntry.Create(assets, "Impostors/Mips", "DownsampleImpostorAtlases");
    }

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, and gives the table and the draw shaders.
    /// </summary>
    /// <remarks>
    /// It runs once a frame.
    /// </remarks>
    public MeshProxies? RenderAtlases(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        int meshCount = world.MeshList.Length;

        // A row for each mesh of the world: the new ones are empty, and the rows are sent again.
        if (_rows.Count != meshCount)
        {
            while (_rows.Count < meshCount)
            {
                _rows.Add(default);
            }

            _rows.RemoveRange(meshCount, _rows.Count - meshCount);
            _rowsVersion++;
        }

        // Each frame asks for each atlas, so that it is kept. The asks come before the wait for the shaders and before
        // the bake, so that a shader that builds again, or a bake that lacks a resource, does not let go of the atlases
        // that are baked.
        _reads.Clear();
        ReadOnlySpan<WorldMesh> meshes = world.MeshList.Span;
        foreach ((int mesh, AtlasDescriptions descriptions) in _atlases)
        {
            // An index that holds a different mesh than before, or none, asks for no atlas: they are of the mesh that
            // left, so they are destroyed.
            bool isInWorld = mesh < meshCount && meshes[mesh].Version == descriptions.Version;
            Atlases atlases = isInWorld ? GetAtlases(frame, graph, descriptions) : default;
            if (isInWorld && frame.LacksResource)
                return null;

            if (isInWorld && !atlases.IsStale)
            {
                AddReads(atlases);

                continue;
            }

            // The mesh is gone, or the atlases do not hold their bake, such as after a flush or in a new world. A mesh
            // that still needs an impostor is baked again.
            _atlases.Remove(mesh);
            if (mesh < meshCount)
                _rows[mesh] = default;

            _rowsVersion++;
        }

        if (
            !graph.IsReady(
                frame,
                _drawVertex,
                _prepassPixel,
                _depthPixel,
                _bakeVertex,
                _mip,
                _encodeBc3,
                _encodeBc4,
                _encodeBc5
            )
        )
        {
            return null;
        }

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        if (frame.LacksResource)
            return null;

        // The reads also hold the atlases that the bake makes in this frame: the prepass and the shadow maps of this
        // frame read them, and the graph orders a pass only by the uses that it declares.
        if (BakeNextMesh(frame, graph, world) is { } baked)
        {
            _atlases[baked.Mesh] = baked.Descriptions;
            AddReads(baked.Atlases);
            _rows[baked.Mesh] = new GpuImpostor
            {
                Albedo = baked.Atlases.Albedo,
                Normal = baked.Atlases.Normal,
                Depth = baked.Atlases.Depth,
                Orm = baked.Atlases.Orm,
                Sampler = sampler,
                Frames = Frames,
                FrameTexels = FrameTexels,
            };
            _rowsVersion++;
        }

        if (frame.LacksResource)
            return null;

        // The rows go to the GPU while a buffer is stale: when the rows changed, and when a buffer holds none.
        Kept<GpuBuffer> keptTable = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(
                ImpostorsResources.Table,
                (long)meshCount * Unsafe.SizeOf<GpuImpostor>(),
                minBytes: 64 * Unsafe.SizeOf<GpuImpostor>()
            ),
            _rowsVersion
        );
        Kept<GpuBuffer> keptTexels = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(ImpostorsResources.Texels, (long)meshCount * sizeof(float)),
            _rowsVersion
        );
        if (frame.LacksResource)
            return null;

        GpuBuffer table = keptTable.Resource;
        GpuBuffer texels = keptTexels.Resource;
        if (keptTable.IsStale || keptTexels.IsStale)
        {
            graph.Upload(frame, table, CollectionsMarshal.AsSpan(_rows));
            Span<float> rowTexels = graph.Upload<float>(frame, texels, meshCount);
            if (frame.LacksResource)
                return null;

            for (int mesh = 0; mesh < rowTexels.Length; mesh++)
            {
                rowTexels[mesh] = _rows[mesh].FrameTexels;
            }
        }

        // A pass that draws proxies reads the table, and with it the atlases that its rows name.
        graph.Link(table, CollectionsMarshal.AsSpan(_reads));

        return new MeshProxies(texels, table, _drawVertex, _depthPixel);
    }

    /// <summary>
    /// The G-buffer step: draws the impostor quads of each view into its G-buffer.
    /// </summary>
    /// <remarks>
    /// They draw after the renderer's batches of the same list, early then late, so that the late culling sees the
    /// early ones.
    /// </remarks>
    public void RenderImpostors(in RenderFrame _, RenderGraph graph, in ImpostorDrawInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        MeshProxies impostors = input.Impostors;
        ReadOnlySpan<Resource> reads =
        [
            gbuffer.Constants,
            gbuffer.View.Row,
            world.Failures,
            draws.Slots,
            impostors.Table,
        ];
        DrawShaders shaders = new(_drawVertex, _prepassPixel) { Depth = DepthMode.TestAndWrite, Cull = CullMode.None };
        GpuConstants header = new(gbuffer.Constants.Id, impostors.Table.Id);
        for (int list = DrawLists.EarlyList; list <= DrawLists.LateList; list++)
        {
            if (!SetRanges(draws, world.Batches.Span, list))
                continue;

            graph
                .Draw(
                    "Draw impostor prepass",
                    shaders,
                    gbuffer.GetTargets(TargetLoad.Keep),
                    header,
                    list == DrawLists.EarlyList ? DeferredStage.PrepassEarly : DeferredStage.PrepassLate
                )
                .Reads(reads)
                .Reads(world.Constants)
                .DrawIndirectCount(draws.ProxyArguments, draws.ProxyCounts, CollectionsMarshal.AsSpan(_ranges));
        }
    }

    // The levels of the atlases: down to 4 texels on a view's side, as Impostors/Mips.slang says.
    private static int GetLevels() => Math.Max(BitOperations.Log2(FrameTexels) - 1, 1);

    // Creates the description of one atlas of format. It is linear, as the mips are averaged in a
    // compute pass, which cannot write an sRGB texture.
    private static TextureDescription CreateAtlasDescription(ResourceHandle<GpuTexture> handle, GpuFormat format) =>
        new(
            handle,
            AtlasTexels,
            AtlasTexels,
            format,
            TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage,
            GetLevels()
        );

    // Creates the description of one block compressed atlas of format, which the bake fills level
    // by level from the blocks that it encodes.
    private static TextureDescription CreateCompressedDescription(
        ResourceHandle<GpuTexture> handle,
        GpuFormat format
    ) =>
        new(
            handle,
            AtlasTexels,
            AtlasTexels,
            format,
            TextureUsages.Sampled | TextureUsages.CopyDestination,
            GetLevels()
        );

    // Gets the atlases of descriptions: the same ones while each frame asks for them. They
    // are stale when one of them does not hold its bake.
    private static Atlases GetAtlases(in RenderFrame frame, RenderGraph graph, in AtlasDescriptions descriptions)
    {
        Kept<GpuTexture> albedo = graph.GetKept(frame, descriptions.Albedo);
        Kept<GpuTexture> normal = graph.GetKept(frame, descriptions.Normal);
        Kept<GpuTexture> depth = graph.GetKept(frame, descriptions.Depth);
        Kept<GpuTexture> orm = graph.GetKept(frame, descriptions.Orm);

        return new Atlases(
            albedo.Resource,
            normal.Resource,
            depth.Resource,
            orm.Resource,
            albedo.IsStale || normal.IsStale || depth.IsStale || orm.IsStale
        );
    }

    // Encodes each level of source into blocks of blockBytes bytes, with
    // encoder on the channels channelA and channelB, and copies
    // each level of blocks into target.
    private static void CompressAtlas(
        in RenderFrame frame,
        RenderGraph graph,
        ShaderEntry encoder,
        GpuTexture source,
        GpuTexture target,
        int blockBytes,
        uint channelA,
        uint channelB
    )
    {
        long total = 0;
        for (int level = 0; level < GetLevels(); level++)
        {
            int blocks = (AtlasTexels >> level) / 4;
            total += (long)blocks * blocks * blockBytes;
        }

        GpuBuffer blocksBuffer = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                new ResourceHandle<GpuBuffer>($"Impostor blocks {target.Id}"),
                total,
                BufferUsages.Storage
            )
        );
        if (frame.LacksResource)
            return;

        long offset = 0;
        for (int level = 0; level < GetLevels(); level++)
        {
            int blocks = (AtlasTexels >> level) / 4;
            graph
                .Compute(
                    "Encode impostor blocks",
                    encoder,
                    new GpuConstants(
                        source.Id,
                        blocksBuffer.Id,
                        (uint)offset,
                        (uint)level | (channelA << 8) | (channelB << 12)
                    ),
                    CullStage.Inputs
                )
                .Reads(source)
                .Writes(blocksBuffer)
                .DispatchOver(blocks, blocks);
            graph.CopyBufferToTexture(blocksBuffer, (ulong)offset, target, level, CullStage.Inputs);
            offset += (long)blocks * blocks * blockBytes;
        }
    }

    private void AddReads(in Atlases atlases)
    {
        _reads.Add(atlases.Albedo);
        _reads.Add(atlases.Normal);
        _reads.Add(atlases.Depth);
        _reads.Add(atlases.Orm);
    }

    // Puts the impostor draw of each opaque and masked batch in list list into _ranges.
    // Returns false when there is none.
    private bool SetRanges(in DrawLists draws, ReadOnlySpan<DrawBatch> batches, int list)
    {
        _ranges.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            if (batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                _ranges.Add(draws.GetProxyRange(list, i));
        }

        return _ranges.Count > 0;
    }

    // Bakes the first mesh that needs an impostor and has none: one that at least MinInstances
    // instances draw, whose first batch is opaque or masked, and whose vertices do not wait for their occlusion, which
    // the bake reads. Returns none when no mesh needs one, or when it is not baked in this frame.
    private (int Mesh, AtlasDescriptions Descriptions, Atlases Atlases)? BakeNextMesh(
        in RenderFrame frame,
        RenderGraph graph,
        GpuWorld world
    )
    {
        ReadOnlySpan<MeshUse> uses = world.MeshUses.Span;
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        for (int mesh = 0; mesh < uses.Length && mesh < _rows.Count; mesh++)
        {
            MeshUse use = uses[mesh];
            if (
                use.InstanceCount < Math.Max(_settings.MinInstances, 1)
                || _atlases.ContainsKey(mesh)
                || world.IsOcclusionPending(mesh)
            )
            {
                continue;
            }

            DrawBatch batch = batches[use.Batch];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            ShaderEntry pixel = _bakePixel with { TypeArguments = [batch.Material] };
            GpuState state = graph.GetState(pixel);
            if (state == GpuState.Failed)
            {
                // The mesh keeps its own draws, and the meshes after it still bake.
                frame.Fail(RenderFailureKind.Shader, "An impostor was not baked", "its bake shader did not build.");

                continue;
            }

            // Also while the shader builds again: what was built before would bake the material as it was, and the
            // mesh keeps its atlases.
            if (state != GpuState.Ready)
                return null;

            // The version of the load and the mesh's index in its model name the atlases: each mesh of a model has
            // the version of the model's load, and a mesh that comes to the index of a mesh that left has another
            // version. The names are made here one time, and each frame asks for the atlases with them.
            WorldMesh loaded = world.MeshList.Span[mesh];
            string name = $"{loaded.Version}.{loaded.Index}";
            AtlasDescriptions descriptions = new(
                loaded.Version,
                CreateCompressedDescription(
                    new ResourceHandle<GpuTexture>($"Impostor albedo {name}"),
                    GpuFormat.Bc3Unorm
                ),
                CreateCompressedDescription(
                    new ResourceHandle<GpuTexture>($"Impostor normal {name}"),
                    GpuFormat.Bc5Unorm
                ),
                CreateCompressedDescription(
                    new ResourceHandle<GpuTexture>($"Impostor depth {name}"),
                    GpuFormat.Bc4Unorm
                ),
                CreateCompressedDescription(new ResourceHandle<GpuTexture>($"Impostor ORM {name}"), GpuFormat.Bc5Unorm)
            );
            Atlases atlases = GetAtlases(frame, graph, descriptions);
            BakeAtlases(frame, graph, world, loaded, use, pixel, atlases);

            return frame.LacksResource ? null : (mesh, descriptions, atlases);
        }

        return null;
    }

    // Records the bake of one mesh: one draw of the mesh into each view's tile of the atlases, as impostor_baker.gd
    // takes a picture of each view.
    private void BakeAtlases(
        in RenderFrame frame,
        RenderGraph graph,
        GpuWorld world,
        in WorldMesh mesh,
        in MeshUse use,
        in ShaderEntry pixel,
        in Atlases atlases
    )
    {
        // The bake and its mips go into atlases of the frame, which the compression turns into the atlases that stay.
        GpuTexture sourceAlbedo = graph.GetTexture(
            frame,
            CreateAtlasDescription(ImpostorsResources.BakeAlbedo, GpuFormat.R8G8B8A8Unorm)
        );
        GpuTexture sourceNormalDepth = graph.GetTexture(
            frame,
            CreateAtlasDescription(ImpostorsResources.BakeNormalDepth, GpuFormat.R8G8B8A8Unorm)
        );
        GpuTexture sourceOrm = graph.GetTexture(
            frame,
            CreateAtlasDescription(ImpostorsResources.BakeOrm, GpuFormat.R8G8Unorm)
        );
        GpuTexture depth = graph.GetTexture(
            frame,
            new TextureDescription(
                ImpostorsResources.BakeDepth,
                AtlasTexels,
                AtlasTexels,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            )
        );

        // The material reads the mesh's own space as the world, with the camera at its origin.
        GpuView view = GpuView.CreateStill(
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            AtlasTexels,
            exposure: 1,
            frameCount: 0
        );
        GpuBuffer viewRow = graph.GetConstants(frame, ImpostorsResources.BakeView, view);
        BakeImpostorConstants row = new()
        {
            View = viewRow,
            World = world.Constants,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        GpuBuffer constants = graph.GetConstants(frame, ImpostorsResources.BakeImpostorConstants, row);
        if (frame.LacksResource)
            return;

        Span<IndexedDraw> draws = new IndexedDraw[Frames * Frames];
        for (int tile = 0; tile < draws.Length; tile++)
        {
            draws[tile] = new IndexedDraw
            {
                Scissor = new Rectangle(
                    tile % Frames * FrameTexels,
                    tile / Frames * FrameTexels,
                    FrameTexels,
                    FrameTexels
                ),
                Constants = new GpuConstants(constants.Id, (uint)tile),
                IndexCount = (uint)mesh.IndexCount,
                FirstIndex = (uint)mesh.FirstIndex,
            };
        }

        graph
            .Draw(
                "Bake impostor",
                new DrawShaders(_bakeVertex, pixel) { Depth = DepthMode.TestAndWrite, Cull = CullMode.None },
                new GpuRenderTargets
                {
                    Colors =
                    [
                        new GpuTarget { Texture = sourceAlbedo, Load = TargetLoad.Clear },
                        new GpuTarget { Texture = sourceNormalDepth, Load = TargetLoad.Clear },
                        new GpuTarget { Texture = sourceOrm, Load = TargetLoad.Clear },
                    ],
                    Depth = new GpuTarget { Texture = depth, Load = TargetLoad.Clear },
                },
                new GpuConstants(constants.Id),
                CullStage.Inputs
            )
            .Reads(constants, viewRow)
            .Reads(world.Constants)
            .DrawIndexed(world.Indices, draws);

        // Each level from the one above it, while a view still has 4 texels a side.
        for (int level = 1; level < GetLevels(); level++)
        {
            graph
                .Compute(
                    "Downsample impostor atlases",
                    _mip,
                    new GpuConstants(sourceAlbedo.Id, sourceNormalDepth.Id, sourceOrm.Id, (uint)level),
                    CullStage.Inputs
                )
                .Writes(sourceAlbedo, sourceNormalDepth, sourceOrm)
                .DispatchOver(AtlasTexels >> level, AtlasTexels >> level);
        }

        // The albedo with its coverage in BC3, the normal's x and y and the occlusion and the roughness in BC5, and
        // the depth in BC4.
        CompressAtlas(frame, graph, _encodeBc3, sourceAlbedo, atlases.Albedo, 16, 0, 0);
        CompressAtlas(frame, graph, _encodeBc5, sourceNormalDepth, atlases.Normal, 16, 0, 1);
        CompressAtlas(frame, graph, _encodeBc4, sourceNormalDepth, atlases.Depth, 8, 3, 0);
        CompressAtlas(frame, graph, _encodeBc5, sourceOrm, atlases.Orm, 16, 0, 1);
    }

    // The version of one mesh, and the descriptions of its atlases, which hold their names.
    private readonly record struct AtlasDescriptions(
        uint Version,
        TextureDescription Albedo,
        TextureDescription Normal,
        TextureDescription Depth,
        TextureDescription Orm
    );

    // The atlases of one mesh in this frame, and whether one of them does not hold its bake.
    private readonly record struct Atlases(
        GpuTexture Albedo,
        GpuTexture Normal,
        GpuTexture Depth,
        GpuTexture Orm,
        bool IsStale
    );
}

/// <summary>
/// What the G-buffer step takes for each view: its G-buffer, the world, the draws that the culling kept, and the
/// impostors of the first step.
/// </summary>
/// <remarks>
/// The renderer drew the G-buffer, and the quads read its constants.
/// </remarks>
internal readonly record struct ImpostorDrawInputs(
    GBuffer GBuffer,
    GpuWorld World,
    DrawLists Draws,
    MeshProxies Impostors
);
