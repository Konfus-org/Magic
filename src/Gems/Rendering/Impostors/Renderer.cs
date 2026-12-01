using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.Impostors;

/// <summary>
/// What the step takes: the scene.
/// </summary>
public readonly record struct ImpostorInputs(GpuScene Scene);

/// <summary>
/// The octahedral impostors of Godot-Octahedral-Impostors (wojtekpil and K. S. Ernest (iFire) Lee, MIT): each mesh
/// that many instances draw gets atlases of its views from a grid over the upper half of the sphere, and an instance
/// far enough away draws as a quad that blends the three views nearest its camera.
/// </summary>
/// <remarks>
/// The plugin bakes in Godot's editor and saves the atlases. Here the step bakes a mesh's atlases on the GPU when its
/// count of instances first reaches <see cref="ImpostorsSettings.MinInstances"/>, one mesh a frame, and keeps them while
/// the mesh is drawn. The culling then sends an instance to its impostor when its bounding sphere is fewer pixels
/// across than a view of the atlas has texels.
/// </remarks>
public sealed class Renderer : IRender<ImpostorInputs, ForwardRendering.Impostors>
{
    /// <summary>
    /// The views across the grid: impostor_baker.gd's default frames_root_number.
    /// </summary>
    private const int Frames = 16;

    private readonly ImpostorsSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _bakeVertex;

    private readonly ShaderEntry _bakePixel;

    private readonly ShaderEntry _drawVertex;

    private readonly ShaderEntry _prepassPixel;

    private readonly ShaderEntry _forwardPixel;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _mip;

    /// <summary>
    /// The impostor row of each mesh, by the index of the mesh.
    /// </summary>
    private readonly List<GpuImpostor> _rows = [];

    /// <summary>
    /// The atlases of each mesh that has them, by the index of the mesh.
    /// </summary>
    private readonly Dictionary<int, Atlases> _atlases = [];

    private readonly List<GpuResource> _reads = [];

    private GpuResource[] _readArray = [];

    private bool _isTableUnsent = true;

    private uint _bakedFrame = uint.MaxValue;

    private uint _instancesVersion = uint.MaxValue;

    internal Renderer(ImpostorsSettings settings, AssetManager assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _bakeVertex = PassShaders.GetEntry(assets, "Impostors/Bake", "BakeImpostorVertex", ShaderStage.Vertex);
        _bakePixel = PassShaders.GetEntry(assets, "Impostors/Bake", "BakeImpostorPixel", ShaderStage.Pixel);
        _drawVertex = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorVertex", ShaderStage.Vertex);
        _prepassPixel = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorPrepassPixel", ShaderStage.Pixel);
        _forwardPixel = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorForwardPixel", ShaderStage.Pixel);
        _depthPixel = PassShaders.GetEntry(assets, "Impostors/Draw", "DrawImpostorDepthPixel", ShaderStage.Pixel);
        _mip = PassShaders.GetEntry(assets, "Impostors/Mips", "cs_impostor_mip");
    }

    /// <summary>
    /// Bakes the atlases of one mesh that needs them, once a frame, and gives the table and the draw shaders.
    /// </summary>
    public ForwardRendering.Impostors? Render(in RenderFrame frame, RenderGraph graph, in ImpostorInputs input)
    {
        GpuScene scene = input.Scene;
        GpuState state = _gpu.GetState(_drawVertex, _prepassPixel, _forwardPixel, _depthPixel, _bakeVertex, _mip);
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
        Result<GpuSampler> sampler = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Linear,
                MipFilter = TextureFilter.Linear,
                Wrap = TextureWrap.Clamp,
            }
        );
        Result found = Result.FindFailure(table, sampler);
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
            if (!graph.Upload(table.Value, CollectionsMarshal.AsSpan(_rows)))
            {
                frame.Fail(RenderFailure.Resource, "The impostors are not drawn", "the upload ring has no room.");

                return null;
            }

            _isTableUnsent = false;
        }

        if (_readArray.Length < _reads.Count)
            _readArray = new GpuResource[(int)BitOperations.RoundUpToPowerOf2((uint)_reads.Count)];

        _reads.CopyTo(_readArray);

        return new ForwardRendering.Impostors(
            table.Value,
            _drawVertex,
            _prepassPixel,
            _forwardPixel,
            _depthPixel,
            _readArray.AsMemory(0, _reads.Count)
        );
    }

    /// <summary>
    /// Bakes the first mesh that needs an impostor and has none: one that at least
    /// <see cref="ImpostorsSettings.MinInstances"/> opaque or masked instances draw.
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
            if (use.InstanceCount < _settings.MinInstances || _atlases.ContainsKey(mesh))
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
                FrameTexels = _settings.FrameTexels,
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
        int size = Frames * _settings.FrameTexels;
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
        GpuView view = new()
        {
            ClipFromWorld = Matrix4x4.Identity,
            UnjitteredClipFromWorld = Matrix4x4.Identity,
            WorldFromClip = Matrix4x4.Identity,
            WorldFromView = Matrix4x4.Identity,
            ViewFromWorld = Matrix4x4.Identity,
            ClipFromView = Matrix4x4.Identity,
            ViewFromClip = Matrix4x4.Identity,
            PreviousViewFromWorld = Matrix4x4.Identity,
            PreviousClipFromWorld = Matrix4x4.Identity,
            PreviousUnjitteredClipFromWorld = Matrix4x4.Identity,
            PreviousClipFromView = Matrix4x4.Identity,
            Exposure = 1,
            Viewport = new Vector4(0, 0, size, size),
        };
        BakeConstants row = new()
        {
            View = viewRow.Value.Id,
            Scene = scene.Constants.Id,
            Instance = (uint)use.FirstInstance,
            Frames = Frames,
        };
        if (!graph.Upload(viewRow.Value, [view]) || !graph.Upload(constants.Value, [row]))
            return Result.Failure("the upload ring has no room.");

        int tile = _settings.FrameTexels;
        Span<IndexedDraw> draws = new IndexedDraw[Frames * Frames];
        for (int frame = 0; frame < draws.Length; frame++)
        {
            draws[frame] = new IndexedDraw
            {
                Scissor = new Rectangle(frame % Frames * tile, frame / Frames * tile, tile, tile),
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
                ForwardStages.Prepare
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
                    ForwardStages.Prepare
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
        int size = Frames * _settings.FrameTexels;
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
    /// The levels of the atlases: down to 4 texels on a view's side, as <c>Impostors/Mips.slang</c> says.
    /// </summary>
    private int GetLevels() => Math.Max(BitOperations.Log2((uint)_settings.FrameTexels) - 1, 1);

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
