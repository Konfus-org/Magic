using System.Drawing;
using System.Numerics;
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
/// that many instances draw gets atlases of its views from a grid over the upper half of the sphere, and an instance
/// far enough away draws as a quad that blends the three views nearest its camera.
/// </summary>
/// <remarks>
/// The plugin bakes in Godot's editor and saves the atlases. Here the step bakes a mesh's atlases on the GPU when its
/// count of instances first reaches <see cref="MinInstances"/>, one mesh a frame, and keeps them while the mesh's
/// model is on the GPU. The culling then sends an instance to its impostor when its bounding sphere is small enough
/// on screen for the texels of a view of the atlas.
/// </remarks>
public sealed class Renderer(Assets assets, GpuResources gpu)
    : IGem,
        IRender<GpuWorld, MeshProxies>,
        IRenderFrom<ImpostorDrawInputs>
{
    /// <summary>
    /// The views across the grid: impostor_baker.gd's default frames_root_number.
    /// </summary>
    private const int Frames = 16;

    /// <summary>
    /// The texels along each side of one view of an atlas. The culling compares the pixels across an instance's
    /// bounding sphere with this, to pick the instances that draw as their impostor. Godot-Octahedral-Impostors'
    /// default is 256: an atlas of 4096 texels over 16 views.
    /// </summary>
    private const int FrameTexels = 128;

    /// <summary>
    /// The texels along each side of an atlas.
    /// </summary>
    private const int AtlasTexels = Frames * FrameTexels;

    /// <summary>
    /// The instances that must draw a mesh before it gets an impostor, which costs three atlases of 16 views a side.
    /// </summary>
    private const int MinInstances = 64;

    /// <summary>
    /// The stage of the bake: after Core's prepare, and before the culling, the prepass and the shadows that read the
    /// atlases in the same frame.
    /// </summary>
    private static readonly RenderStage _prepareDraws = new(5);

    private readonly GpuResources _gpu = gpu;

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
    /// The atlases of each mesh that has them, by the index of the mesh.
    /// </summary>
    private readonly Dictionary<int, Atlases> _atlases = [];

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
    /// Whether <see cref="_rows"/> changed since they were sent: a bake ended, a mesh came or left, or atlases were
    /// lost.
    /// </summary>
    private bool _isTableUnsent = true;

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, and gives the table and the draw shaders. Runs once a frame.
    /// </summary>
    public MeshProxies? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        if (!_gpu.IsReady(frame, _drawVertex, _prepassPixel, _depthPixel, _bakeVertex, _mip))
            return null;

        // A new world has other meshes at the indices.
        if (world.IsNew)
        {
            _atlases.Clear();
            _rows.Clear();
            _versions.Clear();
            _meshesVersion = -1;
            _isTableUnsent = true;
        }

        int meshCount = world.MeshList.Length;
        GpuBuffer table = _gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "Impostor table",
                (long)meshCount * Marshal.SizeOf<GpuImpostor>(),
                minBytes: 64 * Marshal.SizeOf<GpuImpostor>()
            )
        );
        GpuBuffer texels = _gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Impostor texels", (long)meshCount * sizeof(float))
        );
        GpuSampler sampler = _gpu.GetSampler(frame, Samplers.TrilinearClamp);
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
            _isTableUnsent = true;
        }

        if (_meshesVersion != world.MeshesVersion)
        {
            _meshesVersion = world.MeshesVersion;
            DropChanged(world.MeshList.Span);
        }

        // Each frame asks for each atlas, so that it is kept. The asks come before the bake, so that a bake that
        // lacks a resource does not let go of the atlases that are baked.
        foreach ((int mesh, Atlases atlases) in _atlases)
        {
            Atlases kept = GetAtlases(frame, atlases.Descriptions);
            if (frame.LacksResource)
                return null;

            if (kept == atlases)
                continue;

            frame.Fail(RenderFailure.Resource, "An impostor's atlases were lost", "they were made again.");
            _atlases.Remove(mesh);
            _rows[mesh] = default;
            _isTableUnsent = true;
        }

        // The bake comes before the reads, so that they hold the atlases that it bakes in this frame: the prepass and
        // the shadow maps of this frame read them, and the graph orders a pass only by the uses that it declares.
        BakeNext(frame, graph, world, sampler);
        if (frame.LacksResource)
            return null;

        _reads.Clear();
        foreach (Atlases atlases in _atlases.Values)
        {
            _reads.Add(atlases.Albedo);
            _reads.Add(atlases.NormalDepth);
            _reads.Add(atlases.Orm);
        }

        // The rows go to the GPU when they changed, and when a buffer was made again and holds none.
        if (_isTableUnsent || !_gpu.IsUploaded(table) || !_gpu.IsUploaded(texels))
        {
            _texels.Clear();
            foreach (GpuImpostor row in _rows)
            {
                _texels.Add(row.FrameTexels);
            }

            _gpu.Upload(table, CollectionsMarshal.AsSpan(_rows));
            _gpu.Upload(texels, CollectionsMarshal.AsSpan(_texels));
            if (frame.LacksResource)
                return null;

            _isTableUnsent = false;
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
    /// Creates the description of one atlas. It is linear, as the mips are averaged in a compute pass, which cannot
    /// write an sRGB texture.
    /// </summary>
    private static TextureDescription CreateAtlasDescription(string name) =>
        new(
            name,
            AtlasTexels,
            AtlasTexels,
            GpuFormat.R8G8B8A8Unorm,
            TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage,
            GetLevels()
        );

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
    /// instances draw, and whose first batch is opaque or masked.
    /// </summary>
    private void BakeNext(in RenderFrame frame, RenderGraph graph, GpuWorld world, GpuSampler sampler)
    {
        ReadOnlySpan<MeshUse> uses = world.MeshUses.Span;
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        for (int mesh = 0; mesh < uses.Length && mesh < _rows.Count; mesh++)
        {
            MeshUse use = uses[mesh];
            if (use.InstanceCount < MinInstances || _atlases.ContainsKey(mesh))
                continue;

            DrawBatch batch = batches[use.Batch];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            ShaderEntry pixel = _bakePixel with { TypeArguments = [batch.Material] };
            GpuState state = _gpu.GetState(pixel);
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
            Atlases atlases = GetAtlases(
                frame,
                new AtlasDescriptions(
                    CreateAtlasDescription($"Impostor albedo {name}"),
                    CreateAtlasDescription($"Impostor normal depth {name}"),
                    CreateAtlasDescription($"Impostor ORM {name}")
                )
            );
            Bake(frame, graph, world, loaded, use, pixel, atlases);
            if (frame.LacksResource)
                return;

            _atlases[mesh] = atlases;
            _rows[mesh] = new GpuImpostor
            {
                Albedo = atlases.Albedo.Id,
                NormalDepth = atlases.NormalDepth.Id,
                Orm = atlases.Orm.Id,
                Sampler = sampler.Id,
                Frames = Frames,
                FrameTexels = FrameTexels,
            };
            _isTableUnsent = true;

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
        GpuTexture depth = _gpu.GetTexture(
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
        GpuBuffer viewRow = _gpu.GetConstants(frame, "Impostor bake view", view);
        BakeImpostorConstants row = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        GpuBuffer constants = _gpu.GetConstants(frame, "Impostor bake constants", row);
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
    /// Gets the three atlases of <paramref name="descriptions"/>: the same ones while each frame asks for them.
    /// </summary>
    private Atlases GetAtlases(in RenderFrame frame, in AtlasDescriptions descriptions) =>
        new(
            descriptions,
            _gpu.GetTexture(frame, descriptions.Albedo),
            _gpu.GetTexture(frame, descriptions.NormalDepth),
            _gpu.GetTexture(frame, descriptions.Orm)
        );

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
            _isTableUnsent = true;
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
    /// The atlases of one mesh, and the descriptions that ask for them each frame.
    /// </summary>
    private readonly record struct Atlases(
        AtlasDescriptions Descriptions,
        GpuTexture Albedo,
        GpuTexture NormalDepth,
        GpuTexture Orm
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
