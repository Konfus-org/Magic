using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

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
/// on screen for the texels of a view of the atlas.
/// </remarks>
public sealed class Renderer(Assets assets) : IGem, IRender<GpuWorld, MeshProxies>, IRenderFrom<ImpostorDrawInputs>
{
    /// <summary>
    /// The views across the grid. impostor_baker.gd's default frames_root_number is 16. The camera reads one view, and
    /// a light's map the view nearest the light, so 8 views give each view twice the texels in the same atlas.
    /// </summary>
    private const int Frames = 8;

    /// <summary>
    /// The texels along each side of one view of an atlas. The culling compares the pixels across an instance's
    /// bounding sphere with this, to pick the instances that draw as their impostor.
    /// </summary>
    /// <remarks>
    /// Godot-Octahedral-Impostors' default is 256, an atlas of 4096 texels over 16 views: three such atlases of a mesh
    /// take 256 MB of VRAM with their mips. Over 8 views, 256 texels make an atlas of 2048 texels, a quarter of that.
    /// The culling magnifies a view up to 2 times, so an instance switches to its impostor at 512 pixels across.
    /// </remarks>
    private const int FrameTexels = 256;

    /// <summary>
    /// The texels along each side of an atlas.
    /// </summary>
    private const int AtlasTexels = Frames * FrameTexels;

    /// <summary>
    /// The instances that must draw a mesh before it gets an impostor, which costs three atlases of 8 views a side.
    /// </summary>
    private const int MinInstances = 64;

    /// <summary>
    /// The stage of the bake: after Core's prepare, and before the culling, the prepass and the shadows that read the
    /// atlases in the same frame.
    /// </summary>
    private static readonly RenderStage _prepareDraws = new(5);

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

    private readonly ShaderEntry _mip = ShaderEntry.Create(assets, "Impostors/Mips", "DownsampleImpostorAtlases");

    /// <summary>
    /// The impostor row of each mesh, by the index of the mesh.
    /// </summary>
    private readonly List<GpuImpostor> _rows = [];

    /// <summary>
    /// The texels of a view of each mesh's impostor, from <see cref="_rows"/>: the culling's
    /// <see cref="MeshProxies.Texels"/>.
    /// </summary>
    private readonly List<float> _texels = [];

    /// <summary>
    /// What asks for the atlases of each mesh that has them, by the index of the mesh.
    /// </summary>
    private readonly Dictionary<int, AtlasDescriptions> _atlases = [];

    /// <summary>
    /// The atlases of this frame, which each pass that draws an impostor reads.
    /// </summary>
    private readonly List<GpuResource> _reads = [];

    /// <summary>
    /// The impostor draw of each opaque and masked batch of one list of a view.
    /// </summary>
    private readonly List<IndirectRange> _ranges = [];

    /// <summary>
    /// The version of each mesh of the world that this gem follows, by the index of the mesh.
    /// </summary>
    private readonly List<uint> _versions = [];

    private int _meshesVersion = -1;

    /// <summary>
    /// Counts the changes of <see cref="_rows"/>: a bake ended, a mesh came or left, or atlases were lost. The buffers
    /// of the rows are made from it, so a change sends the rows again.
    /// </summary>
    private int _rowsVersion;

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, and gives the table and the draw shaders. Runs once a frame.
    /// </summary>
    public MeshProxies? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        if (!graph.IsReady(frame, _drawVertex, _prepassPixel, _depthPixel, _bakeVertex, _mip))
            return null;

        int meshCount = world.MeshList.Length;
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        if (frame.LacksResource)
            return null;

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

        // Each frame asks for each atlas, so that it is kept. The asks come before the bake, so that a bake that
        // lacks a resource does not let go of the atlases that are baked.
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

        // The reads also hold the atlases that the bake makes in this frame: the prepass and the shadow maps of this
        // frame read them, and the graph orders a pass only by the uses that it declares.
        BakeNext(frame, graph, world, sampler);
        if (frame.LacksResource)
            return null;

        // The rows go to the GPU while a buffer is stale: when the rows changed, and when a buffer holds none.
        Kept<GpuBuffer> keptTable = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(
                "Impostor table",
                (long)meshCount * Unsafe.SizeOf<GpuImpostor>(),
                minBytes: 64 * Unsafe.SizeOf<GpuImpostor>()
            ),
            _rowsVersion
        );
        Kept<GpuBuffer> keptTexels = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing("Impostor texels", (long)meshCount * sizeof(float)),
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
        ReadOnlySpan<GpuResource> reads =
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

    /// <summary>
    /// The levels of the atlases: down to 4 texels on a view's side, as <c>Impostors/Mips.slang</c> says.
    /// </summary>
    private static int GetLevels() => Math.Max(BitOperations.Log2(FrameTexels) - 1, 1);

    /// <summary>
    /// Creates the description of one atlas of <paramref name="format"/>. It is linear, as the mips are averaged in a
    /// compute pass, which cannot write an sRGB texture.
    /// </summary>
    private static TextureDescription CreateAtlasDescription(string name, GpuFormat format) =>
        new(
            name,
            AtlasTexels,
            AtlasTexels,
            format,
            TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage,
            GetLevels()
        );

    /// <summary>
    /// Gets the three atlases of <paramref name="descriptions"/>: the same ones while each frame asks for them. They
    /// are stale when one of them does not hold its bake.
    /// </summary>
    private static Atlases GetAtlases(in RenderFrame frame, RenderGraph graph, in AtlasDescriptions descriptions)
    {
        Kept<GpuTexture> albedo = graph.GetKept(frame, descriptions.Albedo);
        Kept<GpuTexture> normalDepth = graph.GetKept(frame, descriptions.NormalDepth);
        Kept<GpuTexture> orm = graph.GetKept(frame, descriptions.Orm);

        return new Atlases(
            albedo.Resource,
            normalDepth.Resource,
            orm.Resource,
            albedo.IsStale || normalDepth.IsStale || orm.IsStale
        );
    }

    private void AddReads(in Atlases atlases)
    {
        _reads.Add(atlases.Albedo);
        _reads.Add(atlases.NormalDepth);
        _reads.Add(atlases.Orm);
    }

    /// <summary>
    /// Puts the impostor draw of each opaque and masked batch in list <paramref name="list"/> into <c>_ranges</c>.
    /// Returns false when there is none.
    /// </summary>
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

    /// <summary>
    /// Bakes the first mesh that needs an impostor and has none: one that at least <see cref="MinInstances"/>
    /// instances draw, whose first batch is opaque or masked, and whose vertices do not wait for their occlusion, which
    /// the bake reads.
    /// </summary>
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

            if (state != GpuState.Ready)
                return;

            // The version of the load and the mesh's index in its model name the atlases: each mesh of a model has
            // the version of the model's load, and a mesh that comes to the index of a mesh that left has another
            // version. The names are made here one time, and each frame asks for the atlases with them.
            WorldMesh loaded = world.MeshList.Span[mesh];
            string name = $"{loaded.Version}.{loaded.Index}";
            AtlasDescriptions descriptions = new(
                CreateAtlasDescription($"Impostor albedo {name}", GpuFormat.R8G8B8A8Unorm),
                CreateAtlasDescription($"Impostor normal depth {name}", GpuFormat.R8G8B8A8Unorm),
                CreateAtlasDescription($"Impostor ORM {name}", GpuFormat.R8G8Unorm)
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
                NormalDepth = atlases.NormalDepth.Id,
                Orm = atlases.Orm.Id,
                Sampler = sampler.Id,
                Frames = Frames,
                FrameTexels = FrameTexels,
            };
            _rowsVersion++;

            return;
        }
    }

    /// <summary>
    /// Records the bake of one mesh: one draw of the mesh into each view's tile of the atlases, as impostor_baker.gd
    /// takes a picture of each view.
    /// </summary>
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
        GpuTexture depth = graph.GetTexture(
            frame,
            new TextureDescription(
                "Impostor bake depth",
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
        GpuBuffer viewRow = graph.GetConstants(frame, "Impostor bake view", view);
        BakeImpostorConstants row = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        GpuBuffer constants = graph.GetConstants(frame, "Impostor bake constants", row);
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
                        new GpuTarget { Texture = atlases.Albedo, Load = TargetLoad.Clear },
                        new GpuTarget { Texture = atlases.NormalDepth, Load = TargetLoad.Clear },
                        new GpuTarget { Texture = atlases.Orm, Load = TargetLoad.Clear },
                    ],
                    Depth = new GpuTarget { Texture = depth, Load = TargetLoad.Clear },
                },
                new GpuConstants(constants.Id),
                _prepareDraws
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
                    new GpuConstants(atlases.Albedo.Id, atlases.NormalDepth.Id, atlases.Orm.Id, (uint)level),
                    _prepareDraws
                )
                .Writes(atlases.Albedo, atlases.NormalDepth, atlases.Orm)
                .DispatchOver(AtlasTexels >> level, AtlasTexels >> level);
        }
    }

    /// <summary>
    /// Forgets the impostor of each index that holds a different mesh than before, or none: the atlases are of the
    /// mesh that left. No frame asks for them again, so they are destroyed.
    /// </summary>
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

    /// <summary>
    /// The descriptions of the atlases of one mesh, which hold their names.
    /// </summary>
    private readonly record struct AtlasDescriptions(
        TextureDescription Albedo,
        TextureDescription NormalDepth,
        TextureDescription Orm
    );

    /// <summary>
    /// The atlases of one mesh in this frame, and whether one of them does not hold its bake.
    /// </summary>
    private readonly record struct Atlases(GpuTexture Albedo, GpuTexture NormalDepth, GpuTexture Orm, bool IsStale);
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
