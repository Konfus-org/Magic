using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Impostors;

/// <summary>
/// The octahedral impostors of Godot-Octahedral-Impostors (wojtekpil and K. S. Ernest (iFire) Lee, MIT): each mesh
/// that many instances draw gets atlases of its views from a grid over the whole sphere, and an instance
/// far enough away draws as a quad that shows the view of the grid nearest its camera.
/// </summary>
/// <remarks>
/// The plugin bakes in Godot's editor and saves the atlases. Here the step bakes a mesh's atlases on the GPU when its
/// count of instances first reaches <see cref="MinInstances"/>, one mesh a frame, and keeps them while the mesh's
/// model is on the GPU. The culling then sends an instance to its impostor when its bounding sphere is small enough
/// on screen for the texels of a view of the atlas. The bake uses the material of the mesh's first instance, so the
/// impostor of a mesh that two materials draw shows that one material.
/// </remarks>
public sealed class Renderer(Assets assets) : IRender<GpuWorld, MeshProxies>, IRenderFrom<ImpostorDrawInputs>
{
    // The views across the grid. impostor_baker.gd's default frames_root_number is 16. The camera reads one view, and
    // a light's map the view nearest the light, so 8 views give each view twice the texels in the same atlas.
    private const int Frames = 8;

    // The texels along each side of one view of an atlas. The culling compares the pixels across an instance's
    // bounding sphere with this, to pick the instances that draw as their impostor.
    // An instance switches to its impostor where a texel of a view covers one pixel, so this also sets the switch:
    // 512 pixels across. Over 8 views, 512 texels make an atlas of 4096 texels, the size of Godot-Octahedral-Impostors'
    // default atlas (256 texels over 16 views): three such atlases of a mesh take 256 MB of VRAM with their mips.
    private const int FrameTexels = 512;

    // The texels along each side of an atlas.
    private const int AtlasTexels = Frames * FrameTexels;

    // The instances that must draw a mesh before it gets an impostor, which costs three atlases of 8 views a side. Magic's
    // own value, with no source: below 64 draws the mesh's levels cost less than the atlases and the bake.
    private const int MinInstances = 64;

    private readonly ShaderEntry _bakeVertex = ShaderEntry.Create(
        assets,
        "Impostors/Bake",
        "BakeImpostorVertex",
        ShaderStage.Vertex
    );

    private readonly ShaderEntry _bakePixel = ShaderEntry.Create(
        assets,
        "Impostors/Bake",
        "BakeImpostorPixel",
        ShaderStage.Pixel
    );

    private readonly ShaderEntry _drawVertex = ShaderEntry.Create(
        assets,
        "Impostors/Draw",
        "DrawImpostorVertex",
        ShaderStage.Vertex
    );

    private readonly ShaderEntry _prepassPixel = ShaderEntry.Create(
        assets,
        "Impostors/Draw",
        "DrawImpostorPrepassPixel",
        ShaderStage.Pixel
    );

    private readonly ShaderEntry _depthPixel = ShaderEntry.Create(
        assets,
        "Impostors/Draw",
        "DrawImpostorDepthPixel",
        ShaderStage.Pixel
    );

    private readonly ShaderEntry _encodeBc3 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc3");

    private readonly ShaderEntry _encodeBc4 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc4");

    private readonly ShaderEntry _encodeBc5 = ShaderEntry.Create(assets, "Impostors/Compress", "EncodeBc5");

    private readonly ShaderEntry _mip = ShaderEntry.Create(assets, "Impostors/Mips", "DownsampleImpostorAtlases");

    // The impostor row of each mesh, by the index of the mesh.
    private readonly List<GpuImpostor> _rows = [];

    // The texels of a view of each mesh's impostor, from _rows: the culling's
    // MeshProxies.Texels.
    private readonly List<float> _texels = [];

    // What asks for the atlases of each mesh that has them, by the index of the mesh.
    private readonly Dictionary<int, AtlasDescriptions> _atlases = [];

    // The atlases of this frame, which each pass that draws an impostor reads.
    private readonly List<Resource> _reads = [];

    // The impostor draw of each opaque and masked batch of one list of a view.
    private readonly List<IndirectRange> _ranges = [];

    // The version of each mesh of the world that this gem follows, by the index of the mesh.
    private readonly List<uint> _versions = [];

    private int _meshesVersion = -1;

    // Counts the changes of _rows: a bake ended, a mesh came or left, or atlases were lost. The buffers
    // of the rows are made from it, so a change sends the rows again.
    private int _rowsVersion;

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, and gives the table and the draw shaders. Runs once a frame.
    /// </summary>
    public MeshProxies? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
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

        if (_meshesVersion != world.MeshesVersion)
        {
            _meshesVersion = world.MeshesVersion;
            DropChanged(world.MeshList.Span);
        }

        // Each frame asks for each atlas, so that it is kept. The asks come before the wait for the shaders and before
        // the bake, so that a shader that builds again, or a bake that lacks a resource, does not let go of the atlases
        // that are baked.
        _reads.Clear();
        foreach ((int mesh, AtlasDescriptions descriptions) in _atlases)
        {
            Atlases atlases = GetAtlases(frame, graph, descriptions);
            if (frame.LacksResource)
                return null;

            if (!atlases.IsStale && mesh < meshCount)
            {
                AddReads(atlases);

                continue;
            }

            // The atlases do not hold their bake, such as after a flush or in a new world, or their mesh is gone.
            // A mesh that still needs an impostor is baked again.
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
            return null;

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        if (frame.LacksResource)
            return null;

        // The reads also hold the atlases that the bake makes in this frame: the prepass and the shadow maps of this
        // frame read them, and the graph orders a pass only by the uses that it declares.
        BakeNext(frame, graph, world, sampler);
        if (frame.LacksResource)
            return null;

        // The rows go to the GPU while a buffer is stale: when the rows changed, and when a buffer holds none.
        Kept<GpuBuffer> keptTable = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(
                ImpostorsResources.ImpostorTable,
                (long)meshCount * Unsafe.SizeOf<GpuImpostor>(),
                minBytes: 64 * Unsafe.SizeOf<GpuImpostor>()
            ),
            _rowsVersion
        );
        Kept<GpuBuffer> keptTexels = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(ImpostorsResources.ImpostorTexels, (long)meshCount * sizeof(float)),
            _rowsVersion
        );
        if (frame.LacksResource)
            return null;

        GpuBuffer table = keptTable.Resource;
        GpuBuffer texels = keptTexels.Resource;
        if (keptTable.IsStale || keptTexels.IsStale)
        {
            _texels.Clear();
            foreach (GpuImpostor row in _rows)
            {
                _texels.Add(row.FrameTexels);
            }

            graph.Upload(table, CollectionsMarshal.AsSpan(_rows));
            graph.Upload(texels, CollectionsMarshal.AsSpan(_texels));
            if (frame.LacksResource)
                return null;
        }

        // A pass that draws proxies reads the table, and with it the atlases that its rows name.
        graph.Link(table, CollectionsMarshal.AsSpan(_reads));

        return new MeshProxies(texels, table, _drawVertex, _depthPixel);
    }

    /// <summary>
    /// The G-buffer step: draws the impostor quads of each view into its G-buffer, after the renderer's batches of the
    /// same list, early then late, so that the late culling sees the early ones.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in ImpostorDrawInputs input)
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
                    "Prepass impostors",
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
    private static TextureDescription CreateAtlasDescription(ResourceHandle<GpuTexture> id, GpuFormat format) =>
        new(
            id,
            AtlasTexels,
            AtlasTexels,
            format,
            TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage,
            GetLevels()
        );

    // Creates the description of one block compressed atlas of format, which the bake fills level
    // by level from the blocks that it encodes.
    private static TextureDescription CreateCompressedDescription(ResourceHandle<GpuTexture> id, GpuFormat format) =>
        new(id, AtlasTexels, AtlasTexels, format, TextureUsages.Sampled | TextureUsages.CopyDestination, GetLevels());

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
    private static void Compress(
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
                    "Impostor compression",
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
    // the bake reads.
    private void BakeNext(in RenderFrame frame, RenderGraph graph, GpuWorld world, GpuSampler sampler)
    {
        ReadOnlySpan<MeshUse> uses = world.MeshUses.Span;
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        for (int mesh = 0; mesh < uses.Length && mesh < _rows.Count; mesh++)
        {
            MeshUse use = uses[mesh];
            if (use.InstanceCount < MinInstances || _atlases.ContainsKey(mesh) || world.IsOcclusionPending(mesh))
                continue;

            DrawBatch batch = batches[use.Batch];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            ShaderEntry pixel = _bakePixel with { TypeArguments = [batch.Material] };
            GpuState state = graph.GetState(pixel);
            if (state == GpuState.Failed)
            {
                // The mesh keeps its own draws, and the meshes after it still bake.
                frame.Fail(RenderFailure.Shader, "An impostor was not baked", "its bake shader was not built.");

                continue;
            }

            if (!state.IsUsable)
                return;

            // The version of the load and the mesh's index in its model name the atlases: each mesh of a model has
            // the version of the model's load, and a mesh that comes to the index of a mesh that left has another
            // version. The names are made here one time, and each frame asks for the atlases with them.
            WorldMesh loaded = world.MeshList.Span[mesh];
            string name = $"{loaded.Version}.{loaded.Index}";
            AtlasDescriptions descriptions = new(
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
            Bake(frame, graph, world, loaded, use, pixel, atlases);
            if (frame.LacksResource)
                return;

            _atlases[mesh] = descriptions;
            AddReads(atlases);
            _rows[mesh] = new GpuImpostor
            {
                Albedo = atlases.Albedo.Id,
                Normal = atlases.Normal.Id,
                Depth = atlases.Depth.Id,
                Orm = atlases.Orm.Id,
                Sampler = sampler.Id,
                Frames = Frames,
                FrameTexels = FrameTexels,
            };
            _rowsVersion++;

            return;
        }
    }

    // Records the bake of one mesh: one draw of the mesh into each view's tile of the atlases, as impostor_baker.gd
    // takes a picture of each view.
    private void Bake(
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
            CreateAtlasDescription(ImpostorsResources.ImpostorBakeAlbedo, GpuFormat.R8G8B8A8Unorm)
        );
        GpuTexture sourceNormalDepth = graph.GetTexture(
            frame,
            CreateAtlasDescription(ImpostorsResources.ImpostorBakeNormalDepth, GpuFormat.R8G8B8A8Unorm)
        );
        GpuTexture sourceOrm = graph.GetTexture(
            frame,
            CreateAtlasDescription(ImpostorsResources.ImpostorBakeOrm, GpuFormat.R8G8Unorm)
        );
        GpuTexture depth = graph.GetTexture(
            frame,
            new TextureDescription(
                ImpostorsResources.ImpostorBakeDepth,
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
        GpuBuffer viewRow = graph.GetConstants(frame, ImpostorsResources.ImpostorBakeView, view);
        BakeImpostorConstants row = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        GpuBuffer constants = graph.GetConstants(frame, ImpostorsResources.ImpostorBakeConstants, row);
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
                "Impostor bake",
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
                    "Impostor mips",
                    _mip,
                    new GpuConstants(sourceAlbedo.Id, sourceNormalDepth.Id, sourceOrm.Id, (uint)level),
                    CullStage.Inputs
                )
                .Writes(sourceAlbedo, sourceNormalDepth, sourceOrm)
                .DispatchOver(AtlasTexels >> level, AtlasTexels >> level);
        }

        // The albedo with its coverage in BC3, the normal's x and y and the occlusion and the roughness in BC5, and
        // the depth in BC4.
        Compress(frame, graph, _encodeBc3, sourceAlbedo, atlases.Albedo, 16, 0, 0);
        Compress(frame, graph, _encodeBc5, sourceNormalDepth, atlases.Normal, 16, 0, 1);
        Compress(frame, graph, _encodeBc4, sourceNormalDepth, atlases.Depth, 8, 3, 0);
        Compress(frame, graph, _encodeBc5, sourceOrm, atlases.Orm, 16, 0, 1);
    }

    // Forgets the impostor of each index that holds a different mesh than before, or none: the atlases are of the
    // mesh that left. No frame asks for them again, so they are destroyed.
    private void DropChanged(ReadOnlySpan<WorldMesh> meshes)
    {
        CollectionsMarshal.SetCount(_versions, Math.Min(_versions.Count, meshes.Length));
        while (_versions.Count < meshes.Length)
        {
            _versions.Add(0);
        }

        for (int mesh = 0; mesh < meshes.Length; mesh++)
        {
            if (_versions[mesh] == meshes[mesh].Version)
                continue;

            _versions[mesh] = meshes[mesh].Version;
            if (!_atlases.Remove(mesh))
                continue;

            _rows[mesh] = default;
            _rowsVersion++;
        }
    }

    // The descriptions of the atlases of one mesh, which hold their names.
    private readonly record struct AtlasDescriptions(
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
/// What the G-buffer step takes for each view: its G-buffer, which the renderer drew and whose constants the quads
/// read, the world, the draws that the culling kept, and the impostors of the first step.
/// </summary>
public readonly record struct ImpostorDrawInputs(
    GBuffer GBuffer,
    GpuWorld World,
    DrawLists Draws,
    MeshProxies Impostors
);
