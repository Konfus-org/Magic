using System.Collections.Immutable;
using System.Drawing;
using System.Linq;
using System.Numerics;
using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// The render graph over the GPU in memory, for the test of a render feature that the test calls itself.
/// </summary>
/// <remarks>
/// A test makes the part of a gem, begins a frame, calls the feature with inputs of its own, and presents the frame to
/// see the passes that the feature recorded. No gem's feature runs by itself, so the frame holds only what the test
/// called.
/// </remarks>
public sealed class RenderTestRun : Disposable
{
    private readonly TestRun _run;

    private readonly RenderState _state;

    private readonly Lines _lines = new();

    private uint _frameIndex;

    /// <summary>
    /// Starts a run with the gems that <paramref name="gems"/> register beside the GPU in memory.
    /// </summary>
    public RenderTestRun(params ReadOnlySpan<Action<GemRegistration>> gems)
        : this([], gems) { }

    /// <summary>
    /// Starts a run whose project holds <paramref name="assets"/>.
    /// </summary>
    public RenderTestRun(ImmutableArray<TestAsset> assets, params ReadOnlySpan<Action<GemRegistration>> gems)
    {
        _run = new TestRun(
            assets,
            [gem => gem.Provides<IGraphicsApi>(_ => Api).Provides<IShaderCompiler>(_ => Compiler), .. gems]
        );
        Track(_run);
        _state = _run.Get<RenderState>();
        Track(_run.Get<Log>().Register(_lines));
    }

    /// <summary>
    /// The GPU of the run.
    /// </summary>
    public FakeGraphicsApi Api { get; } = new() { Window = new(64, 32) };

    /// <summary>
    /// The compiler of the run, which tells the params of the material shaders.
    /// </summary>
    public FakeShaderCompiler Compiler { get; } = new();

    /// <summary>
    /// The materials of the run, which <see cref="UpdateMaterials"/> takes in.
    /// </summary>
    public GpuMaterials Materials => _run.Get<GpuMaterials>();

    /// <summary>
    /// The graph that a feature records into.
    /// </summary>
    public RenderGraph Graph => _run.Get<RenderGraph>();

    /// <summary>
    /// The assets of the run, which know no shader file: a feature asks for its shaders by their names all the same.
    /// </summary>
    public Assets Assets => _run.Get<Assets>();

    /// <summary>
    /// The log of the run.
    /// </summary>
    public Log Log => _run.Get<Log>();

    /// <summary>
    /// The lines that the run logged since it started.
    /// </summary>
    public IReadOnlyList<string> Lines => _lines.Messages;

    /// <summary>
    /// Makes a batch of one draw that casts shadows, of the material <paramref name="material"/>.
    /// </summary>
    public static DrawBatch CreateBatch(BatchPhase phase, string material = "Paint") =>
        new(
            new ShaderTypeArgument(new AssetHandle<Shader>(1), material),
            phase,
            AlphaMode.Opaque,
            IsDoubleSided: false,
            CastsShadows: true,
            FirstDraw: 0,
            MaxDraws: 1
        );

    /// <summary>
    /// The world with the vertices of each mesh of <paramref name="isPending"/> that is true still without their
    /// occlusion.
    /// </summary>
    public static GpuWorld SetPendingOcclusion(in GpuWorld world, params bool[] isPending) =>
        world with
        {
            PendingOcclusion = isPending,
        };

    /// <summary>
    /// The part or the service of the type <typeparamref name="T"/>.
    /// </summary>
    public T Get<T>()
        where T : class => _run.Get<T>();

    /// <summary>
    /// Begins the next frame, at the time <paramref name="sec"/>, for the view <paramref name="view"/>.
    /// </summary>
    public RenderFrame BeginFrame(double sec = 0, int view = 0, DebugView? debugView = null)
    {
        _state.BeginFrame();

        return new RenderFrame(TestRun.CreateFrame(sec, _frameIndex++), view, debugView, _state);
    }

    /// <summary>
    /// Takes in the materials that loaded, as Core does in each frame before the features run.
    /// </summary>
    public void UpdateMaterials(in RenderFrame frame) => Materials.Update(frame, keepSinceSec: 0);

    /// <summary>
    /// Loads again what the materials made from the asset with <paramref name="id"/>, as Core does when its file
    /// changed.
    /// </summary>
    public void ReloadMaterials(ulong id) => Materials.Reload(id);

    /// <summary>
    /// Presents the passes that were recorded since the last frame, and gives them in the order that they run.
    /// </summary>
    public IReadOnlyList<GpuPass> Present()
    {
        GpuResources gpu = _run.Get<GpuResources>();
        gpu.Present(Graph.Finish());
        gpu.DestroyUnused();

        return Api.Passes;
    }

    /// <summary>
    /// The one pass named <paramref name="name"/> of the last frame that was presented.
    /// </summary>
    public GpuPass GetPass(string name) => Api.Passes.Single(pass => pass.Name == name);

    /// <summary>
    /// Forgets what the frames before drew, as the <c>flush</c> command does.
    /// </summary>
    public void Flush() => _run.Get<GpuResources>().Flush();

    /// <summary>
    /// Runs what is posted to the engine threads until <paramref name="done"/> holds.
    /// </summary>
    public void UpdateUntil(Func<bool> done) => _run.UpdateUntil(done);

    /// <inheritdoc cref="TestRun.WriteAsset{T}(string, ulong, string)"/>
    public AssetHandle<T> WriteAsset<T>(string name, ulong id, string text)
        where T : IAsset<T> => _run.WriteAsset<T>(name, id, text);

    /// <inheritdoc cref="TestRun.DeleteAsset"/>
    public void DeleteAsset(string name) => _run.DeleteAsset(name);

    /// <summary>
    /// Makes a buffer for an input of a feature.
    /// </summary>
    public GpuBuffer CreateBuffer(string name) =>
        Api.CreateBuffer(new BufferDescription(new ResourceHandle<GpuBuffer>(name), 256)).Value;

    /// <summary>
    /// Makes a texture for an input of a feature.
    /// </summary>
    public GpuTexture CreateTexture(string name, Size size) =>
        Api.CreateTexture(
            new TextureDescription(
                new ResourceHandle<GpuTexture>(name),
                size.Width,
                size.Height,
                GpuFormat.R16G16B16A16Sfloat
            )
        ).Value;

    /// <summary>
    /// Makes a view of a camera at <paramref name="position"/> that looks along +Z, with 90 degrees from its bottom to
    /// its top.
    /// </summary>
    public RenderView CreateView(Size size, Vector3 position = default, int index = 0)
    {
        const float Near = 0.1f;
        const float FieldOfView = MathF.PI / 2;
        Matrix4x4 viewFromWorld = Matrix4x4.CreateTranslation(-position);
        Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(
            FieldOfView,
            (float)size.Width / size.Height,
            Near
        );

        return new RenderView
        {
            Index = index,
            Size = size,
            OutputSize = size,
            Row = CreateBuffer("View"),
            Depth = CreateTexture("Depth", size),
            Matrices = new ViewMatrices(
                viewFromWorld,
                Matrix4x4.CreateTranslation(position),
                clipFromView,
                viewFromWorld * clipFromView,
                position,
                Near,
                FieldOfView,
                Vector2.Zero
            ),
            Exposure = 0.5f,
            FrameIndex = _frameIndex,
            RenderTexture = GpuTexture.None,
            Section = new Rectangle(Point.Empty, size),
        };
    }

    /// <summary>
    /// Makes the world on the GPU with an instance and a draw for each of <paramref name="batches"/>, and with no
    /// light.
    /// </summary>
    public GpuWorld CreateWorld(params ReadOnlySpan<DrawBatch> batches) =>
        new()
        {
            Constants = CreateBuffer("World constants"),
            Frame = new WorldFrame(),
            Vertices = CreateBuffer("Vertices"),
            Indices = CreateBuffer("Indices"),
            Meshes = CreateBuffer("Meshes"),
            Instances = CreateBuffer("Instances"),
            InstanceCount = batches.Length,
            MeshList = ReadOnlyMemory<WorldMesh>.Empty,
            Materials = CreateBuffer("Materials"),
            Failures = CreateBuffer("Failures"),
            BatchRows = CreateBuffer("Batches"),
            Draws = CreateBuffer("Draws"),
            Batches = batches.ToArray(),
            DrawCount = batches.Length,
            Sun = null,
            Illuminance = 0,
            FrameIndex = _frameIndex,
        };

    /// <summary>
    /// The world of the run as the render thread gets it, with each entity that the test made. The run needs the
    /// gem of an ECS, such as <see cref="FakeEcs"/>.
    /// </summary>
    public WorldFrame CreateWorldFrame()
    {
        WorldFrame frame = new();
        frame.Fill(Get<World>().Entities);

        return frame;
    }
}
