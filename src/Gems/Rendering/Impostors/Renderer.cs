using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.Impostors;

/// <summary>
/// What the step takes: the scene.
/// </summary>
public readonly record struct ImpostorInputs(GpuScene Scene);

/// <summary>
/// What the G-buffer step takes for each view: its G-buffer, the scene, the draws that the culling kept, the impostors
/// of the first step, and the surfaces that the renderer drew, whose constants the quads read.
/// </summary>
public readonly record struct ImpostorDrawInputs(
    GBuffer GBuffer,
    GpuScene Scene,
    DrawLists Draws,
    MeshProxies Impostors,
    DrawnSurfaces Surfaces
);

/// <summary>
/// The octahedral impostors of Godot-Octahedral-Impostors (wojtekpil and K. S. Ernest (iFire) Lee, MIT): each mesh
/// that many instances draw gets atlases of its views from a grid over the upper half of the sphere, and an instance
/// far enough away draws as a quad that blends the three views nearest its camera.
/// </summary>
/// <remarks>
/// The plugin bakes in Godot's editor and saves the atlases. Here the step bakes a mesh's atlases on the GPU when its
/// count of instances first reaches <see cref="MinInstances"/>, one mesh a frame, and keeps them while
/// the mesh is drawn. The culling then sends an instance to its impostor when its bounding sphere is fewer pixels
/// across than a view of the atlas has texels.
/// </remarks>
public sealed class Renderer : IRender<ImpostorInputs, MeshProxies>, IRenderFrom<ImpostorDrawInputs>
{
    /// <summary>
    /// The views across the grid: impostor_baker.gd's default frames_root_number.
    /// </summary>
    private const int Frames = 16;

    /// <summary>
    /// The texels along each side of one view of an atlas. An instance draws as its impostor once its bounding sphere
    /// is fewer pixels across than this, so the impostor is never magnified. Godot-Octahedral-Impostors' default is
    /// 256: an atlas of 4096 texels over 16 views.
    /// </summary>
    private const int FrameTexels = 128;

    /// <summary>
    /// The instances that must draw a mesh before it gets an impostor, which costs three atlases of 16 views a side.
    /// </summary>
    private const int MinInstances = 64;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _bakeVertex;

    private readonly ShaderEntry _bakePixel;

    private readonly ShaderEntry _drawVertex;

    private readonly ShaderEntry _prepassPixel;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _mip;

    /// <summary>
    /// The impostor row of each mesh, by the index of the mesh.
    /// </summary>
    private readonly List<GpuImpostor> _rows = [];

    /// <summary>
    /// The texels of a view of each mesh's impostor, from <see cref="_rows"/>: Core's <see cref="MeshProxies.Texels"/>.
    /// </summary>
    private readonly List<float> _texels = [];

    /// <summary>
    /// The atlases of each mesh that has them, by the index of the mesh.
    /// </summary>
    private readonly Dictionary<int, Atlases> _atlases = [];

    private readonly List<GpuResource> _reads = [];

    private GpuResource[] _readArray = [];

    /// <summary>
    /// The impostor draw of each opaque and masked batch of one list of a view.
    /// </summary>
    private readonly List<IndirectRange> _ranges = [];

    private bool _isTableUnsent = true;

    private uint _bakedFrame = uint.MaxValue;

    private uint _instancesVersion = uint.MaxValue;

    internal Renderer(Assets assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _bakeVertex = PassShaders.GetEntry(assets, "Impostors/Bake", "BakeImpostorVertex", ShaderStage.Vertex);
        _bakePixel = PassShaders.GetEntry(assets, "Impostors/Bake", "BakeImpostorPixel", ShaderStage.Pixel);
        _drawVertex = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorVertex", ShaderStage.Vertex);
        _prepassPixel = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorPrepassPixel", ShaderStage.Pixel);
        _depthPixel = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorDepthPixel", ShaderStage.Pixel);
        _mip = PassShaders.GetEntry(assets, "Impostors/Mips", "cs_impostor_mip");
    }

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, once a frame, and gives the table and the draw shaders.
    /// </summary>
    public MeshProxies? Render(in RenderFrame frame, RenderGraph graph, in ImpostorInputs input)
    {
        GpuScene scene = input.Scene;
        GpuState state = _gpu.GetState(_drawVertex, _prepassPixel, _depthPixel, _bakeVertex, _mip);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "The impostors are not drawn", "a shader of the gem was not built.");

        if (state != GpuState.Ready)
            return null;

        if (scene.IsWorldNew)
            Clear();

        int meshCount = scene.MeshList.Length;
        Result<GpuBuffer> table = _gpu.GetBuffer(
            new BufferDescription(
                "Impostor table",
                BitOperations.RoundUpToPowerOf2((uint)Math.Max(meshCount, 64)) * Marshal.SizeOf<GpuImpostor>()
            )
        );
        Result<GpuBuffer> texels = _gpu.GetBuffer(
            new BufferDescription(
                "Impostor texels",
                BitOperations.RoundUpToPowerOf2((uint)Math.Max(meshCount, 64)) * sizeof(float)
            )
        );
        Result<GpuSampler> sampler = _gpu.GetSampler(Samplers.TrilinearClamp);
        Result found = Result.FindFailure(table, texels, sampler);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The impostors are not drawn", found.Error);

            return null;
        }

        // A table that grew is a new buffer, whose rows are sent again.
        if (_rows.Count != meshCount)
        {
            while (_rows.Count < meshCount)
            {
                _rows.Add(default);
            }

            _rows.RemoveRange(meshCount, _rows.Count - meshCount);
            _isTableUnsent = true;
        }

        // The bake comes first, so that the reads below hold the atlases that it bakes in this frame: the prepass and
        // the shadow maps of this frame read them, and the graph orders a pass only by the uses that it declares.
        if (_bakedFrame != scene.FrameCount)
        {
            _bakedFrame = scene.FrameCount;
            Result baked = BakeNext(graph, scene, sampler.Value);
            if (!baked.Ok)
                frame.Fail(RenderFailure.Resource, "An impostor was not baked", baked.Error);
        }

        // Each frame asks for each atlas, so that it is kept.
        _reads.Clear();
        foreach ((int mesh, Atlases atlases) in _atlases)
        {
            Result<Atlases> kept = GetAtlases(mesh);
            if (!kept.Ok || kept.Value != atlases)
            {
                frame.Fail(
                    RenderFailure.Resource,
                    "An impostor's atlases were lost",
                    kept.Ok ? "they were made again." : kept.Error
                );
                _atlases.Remove(mesh);
                _rows[mesh] = default;
                _isTableUnsent = true;
                continue;
            }

            _reads.Add(atlases.Albedo);
            _reads.Add(atlases.NormalDepth);
            _reads.Add(atlases.Orm);
        }

        if (_isTableUnsent)
        {
            _texels.Clear();
            foreach (GpuImpostor row in _rows)
            {
                _texels.Add(row.FrameTexels);
            }

            if (
                !graph.Upload(table.Value, CollectionsMarshal.AsSpan(_rows))
                || !graph.Upload(texels.Value, CollectionsMarshal.AsSpan(_texels))
            )
            {
                frame.FailUpload("The impostors are not drawn");

                return null;
            }

            _isTableUnsent = false;
        }

        if (_readArray.Length < _reads.Count)
            _readArray = new GpuResource[(int)BitOperations.RoundUpToPowerOf2((uint)_reads.Count)];

        _reads.CopyTo(_readArray);

        return new MeshProxies(
            texels.Value,
            table.Value,
            _drawVertex,
            _depthPixel,
            _readArray.AsMemory(0, _reads.Count)
        );
    }

    /// <summary>
    /// The G-buffer step: draws the impostor quads of each view into its G-buffer, after the renderer's batches of the
    /// same list, early then late, so that the late culling sees the early ones.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in ImpostorDrawInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        GpuScene scene = input.Scene;
        DrawLists draws = input.Draws;
        MeshProxies impostors = input.Impostors;
        ReadOnlySpan<GpuResource> reads =
        [
            input.Surfaces.Constants,
            gbuffer.View.Row,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            scene.Failures,
            draws.Slots,
            impostors.Table,
        ];
        DrawShaders shaders = new(_drawVertex, _prepassPixel) { Depth = DepthMode.TestAndWrite, Cull = CullMode.None };
        GpuConstants header = new(input.Surfaces.Constants.Id, impostors.Table.Id);
        for (int list = DrawLists.EarlyList; list <= DrawLists.LateList; list++)
        {
            if (!SetRanges(draws, scene.Batches.Span, list))
                continue;

            graph
                .Draw(
                    "Prepass impostors",
                    shaders,
                    gbuffer.GetTargets(TargetLoad.Keep),
                    header,
                    list == DrawLists.EarlyList ? RenderStage.PrepassEarly : RenderStage.PrepassLate
                )
                .Reads(reads)
                .Reads(impostors.Reads.Span)
                .DrawIndirectCount(draws.ProxyArguments, draws.ProxyCounts, CollectionsMarshal.AsSpan(_ranges));
        }
    }

    /// <summary>
    /// The levels of the atlases: down to 4 texels on a view's side, as <c>Impostors/Mips.slang</c> says.
    /// </summary>
    private static int GetLevels() => Math.Max(BitOperations.Log2(FrameTexels) - 1, 1);

    /// <summary>
    /// Puts the impostor draw of each opaque and masked batch in list <paramref name="list"/> into <c>_ranges</c>.
    /// Returns false when there is none.
    /// </summary>
    private bool SetRanges(in DrawLists draws, ReadOnlySpan<SceneBatch> batches, int list)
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
    /// Bakes the first mesh that needs an impostor and has none: one that at least
    /// <see cref="MinInstances"/> opaque or masked instances draw.
    /// </summary>
    private Result BakeNext(RenderGraph graph, GpuScene scene, GpuSampler sampler)
    {
        ReadOnlySpan<SceneMeshUse> uses = scene.MeshUses.Span;
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        if (_instancesVersion != scene.InstancesVersion)
        {
            _instancesVersion = scene.InstancesVersion;
            _isTableUnsent = true;
        }

        for (int mesh = 0; mesh < uses.Length && mesh < _rows.Count; mesh++)
        {
            SceneMeshUse use = uses[mesh];
            if (use.InstanceCount < MinInstances || _atlases.ContainsKey(mesh))
                continue;

            SceneBatch batch = batches[use.Batch];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            ShaderEntry pixel = _bakePixel with { TypeArguments = [batch.Material] };
            if (_gpu.GetState(pixel) != GpuState.Ready)
                return Result.Success();

            Result<Atlases> atlases = GetAtlases(mesh);
            if (!atlases.Ok)
                return Result.Failure(atlases.Error);

            Result recorded = Bake(graph, scene, scene.MeshList.Span[mesh], use, pixel, atlases.Value);
            if (!recorded.Ok)
                return recorded;

            _atlases[mesh] = atlases.Value;
            _rows[mesh] = new GpuImpostor
            {
                Albedo = atlases.Value.Albedo.Id,
                NormalDepth = atlases.Value.NormalDepth.Id,
                Orm = atlases.Value.Orm.Id,
                Sampler = sampler.Id,
                Frames = Frames,
                FrameTexels = FrameTexels,
            };
            _isTableUnsent = true;

            return Result.Success();
        }

        return Result.Success();
    }

    /// <summary>
    /// Records the bake of one mesh: one draw of the mesh into each view's tile of the atlases, as impostor_baker.gd
    /// takes a picture of each view.
    /// </summary>
    private Result Bake(
        RenderGraph graph,
        GpuScene scene,
        in SceneMesh mesh,
        in SceneMeshUse use,
        in ShaderEntry pixel,
        in Atlases atlases
    )
    {
        int size = Frames * FrameTexels;
        Result<GpuTexture> depth = _gpu.GetTexture(
            new TextureDescription(
                "Impostor bake depth",
                size,
                size,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            )
        );
        Result<GpuBuffer> viewRow = _gpu.GetBuffer(
            new BufferDescription("Impostor bake view", Marshal.SizeOf<GpuView>())
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Impostor bake constants", Marshal.SizeOf<BakeConstants>())
        );
        Result found = Result.FindFailure(depth, viewRow, constants);
        if (!found.Ok)
            return found;

        // The material reads the mesh's own space as the world, with the camera at its origin.
        GpuView view = GpuView.CreateStill(
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            size,
            exposure: 1,
            frameCount: 0
        );
        BakeConstants row = new()
        {
            View = viewRow.Value.Id,
            Scene = scene.Constants.Id,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        if (!graph.Upload(viewRow.Value, [view]) || !graph.Upload(constants.Value, [row]))
            return Result.Failure("the upload ring has no room.");

        Span<IndexedDraw> draws = new IndexedDraw[Frames * Frames];
        for (int frame = 0; frame < draws.Length; frame++)
        {
            draws[frame] = new IndexedDraw
            {
                Scissor = new Rectangle(
                    frame % Frames * FrameTexels,
                    frame / Frames * FrameTexels,
                    FrameTexels,
                    FrameTexels
                ),
                Constants = new GpuConstants(constants.Value.Id, (uint)frame),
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
                    Depth = new GpuTarget { Texture = depth.Value, Load = TargetLoad.Clear },
                },
                new GpuConstants(constants.Value.Id),
                RenderStage.PrepareDraws
            )
            .Reads(constants.Value, viewRow.Value, scene.Constants, scene.Vertices, scene.Instances, scene.Meshes)
            .Reads(scene.Materials)
            .DrawIndexed(scene.Indices, draws);

        // Each level from the one above it, while a view still has 4 texels a side.
        for (int level = 1; level < GetLevels(); level++)
        {
            graph
                .Compute(
                    "Impostor mips",
                    _mip,
                    new GpuConstants(atlases.Albedo.Id, atlases.NormalDepth.Id, atlases.Orm.Id, (uint)level),
                    RenderStage.PrepareDraws
                )
                .Writes(atlases.Albedo, atlases.NormalDepth, atlases.Orm)
                .DispatchOver(size >> level, size >> level);
        }

        return Result.Success();
    }

    /// <summary>
    /// Gets the three atlases of a mesh, the same ones while their size stays the same.
    /// </summary>
    private Result<Atlases> GetAtlases(int mesh)
    {
        int size = Frames * FrameTexels;
        int levels = GetLevels();

        // Linear, as the mips are averaged in a compute pass, which cannot write an sRGB texture.
        const TextureUsages Usage = TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage;
        Result<GpuTexture> albedo = _gpu.GetTexture(
            new TextureDescription($"Impostor albedo {mesh}", size, size, GpuFormat.R8G8B8A8Unorm, Usage, levels)
        );
        Result<GpuTexture> normalDepth = _gpu.GetTexture(
            new TextureDescription($"Impostor normal depth {mesh}", size, size, GpuFormat.R8G8B8A8Unorm, Usage, levels)
        );
        Result<GpuTexture> orm = _gpu.GetTexture(
            new TextureDescription($"Impostor ORM {mesh}", size, size, GpuFormat.R8G8B8A8Unorm, Usage, levels)
        );
        Result found = Result.FindFailure(albedo, normalDepth, orm);

        return found.Ok
            ? Result.Success(new Atlases(albedo.Value, normalDepth.Value, orm.Value))
            : Result.Failure(found.Error);
    }

    /// <summary>
    /// Forgets every impostor, for a new world.
    /// </summary>
    private void Clear()
    {
        _atlases.Clear();
        _rows.Clear();
        _isTableUnsent = true;
    }

    /// <summary>
    /// The atlases of one mesh.
    /// </summary>
    private readonly record struct Atlases(GpuTexture Albedo, GpuTexture NormalDepth, GpuTexture Orm);
}
