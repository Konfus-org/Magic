using System.Collections.Immutable;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using RendererComponent = Magic.Ecs.Components.Renderer;

namespace Magic.Graphics;

/// <summary>
/// Core's render steps, each render form after each form whose output it takes.
/// </summary>
/// <remarks>
/// <c>Gems.Render</c> schedules these steps with the gems' steps on the render thread; they record into the shared graph.
/// </remarks>
internal sealed class Rendering
    : Disposable,
        IRenderInto<GpuWorld>,
        IRender<ViewsInputs, RenderViews>,
        IRender<ViewInputs, RenderView>,
        IRenderFrom<GpuWorld>,
        IRenderFrom<ShowInputs>,
        IRender,
        IHookIntoDomainLoading
{
    private const int SettleFrames = 30;

    /// <summary>
    /// The frames that a new world draws with all it needs before it counts as settled.
    /// </summary>
    private readonly Mailbox<WorldFrame> _worldFrames = new();

    private readonly Threads _threads;

    /// <summary>
    /// The cover of a load, which a run with a GPU provider has.
    /// </summary>
    private Cover? _loadCover;

    private readonly RendererPublisher _publisher = new();

    private DrawBatch[] _batchArray = [];

    private MeshUse[] _meshUseArray = [];

    private ImmutableArray<AssetHandle<Domain>> _domains = [];

    private uint _frameCount;

    /// <summary>
    /// The row of the world's constants that the buffer holds.
    /// </summary>
    private WorldConstants _sentRow;

    /// <summary>
    /// The <see cref="RenderFrame.AppSec"/> of the last frame of the world: the time of its asks for assets.
    /// </summary>
    private double _lastSec;

    private TaskCompletionSource? _settled;

    private int _settledFrames;

    // Set by a flush on any thread. The render thread takes it at the next frame of the world.
    private bool _isUnloadAsked;

    private readonly List<ViewTarget> _views = [];

    /// <summary>
    /// What each view keeps from its last frame, by its index.
    /// </summary>
    private readonly List<ViewHistory> _histories = [];

    private readonly DebugView _depthView = new("Output", "Depth", "The distance to the nearest surface.");

    /// <summary>
    /// The shaders that fill the window with one colour: black behind the views, and the cover of a load.
    /// </summary>
    private DrawShaders _cover;

    /// <summary>
    /// The shaders that encode the picture of a view into its output.
    /// </summary>
    private DrawShaders _output;

    private readonly List<string> _screenshots = [];

    /// <summary>
    /// The screenshots asked for on the game thread, which no frame may lose.
    /// </summary>
    private readonly Channel<string> _asked = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    /// <summary>
    /// The ids of the assets whose files changed, told on the game thread, which the GPU loads again.
    /// </summary>
    private readonly Channel<ulong> _changed = Channel.CreateUnbounded<ulong>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    /// <summary>
    /// What this frame shows in the window, in the order that it draws: each view's light, its output and its part of
    /// the window, for the screenshots. The light is the picture after a gem that resolves it, before the post effects:
    /// what the viewer sees. Without a gem that resolves it, it is the lit picture.
    /// </summary>
    private readonly List<(GpuTexture Light, GpuTexture Output, Rectangle Section)> _windowViews = [];

    /// <summary>
    /// The size of the picture that the sections of <see cref="_windowViews"/> are parts of.
    /// </summary>
    private Size _windowSize;

    /// <summary>
    /// What the light of each view of the window is multiplied by, which an HDR screenshot takes out again.
    /// </summary>
    private float _exposure;

    private float _coverOpacity;

    private GpuTexture _window;

    /// <summary>
    /// The light that lights the world in this frame, as Core's world step picked it, for the colour of the cover.
    /// </summary>
    private Sun? _sun;

    internal Rendering(Threads threads)
    {
        _threads = threads;
        Frames = Track(new FrameHandoff(threads));
        DebugViews = new();
        Graph = new RenderGraph(State);
    }

    /// <summary>
    /// How each frame goes from the game thread to the render thread.
    /// </summary>
    internal FrameHandoff Frames { get; }

    /// <summary>
    /// Whether this run has a GPU provider.
    /// </summary>
    internal bool CanPresent => Gpu is not null;

    internal RenderGraph Graph { get; }

    internal RenderState State { get; } = new();

    internal DebugViews DebugViews { get; }

    internal Resources? Gpu { get; private set; }

    private Assets? AssetStore { get; set; }

    private GpuMeshes? Meshes { get; set; }

    private GpuTextures? Textures { get; set; }

    private GpuMaterials? Materials { get; set; }

    private GpuFailures? WorldFailures { get; set; }

    private Instances? WorldInstances { get; set; }

    private OcclusionBaker? Occlusion { get; set; }

    private IFileSystem? FileSystem { get; set; }

    private EventCoordinator? Events { get; set; }

    private ViewSettings? Settings { get; set; }

    private UpscalingSettings? Upscaling { get; set; }

    private OutputSettings? Output { get; set; }

    private FailureBanner? Banner { get; set; }

    public GpuWorld? Render(in RenderFrame frame, RenderGraph graph)
    {
        if (_worldFrames.TakeNewest() is not { } worldFrame)
            return null;

        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuTextures textures = Textures ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuMeshes meshes = Meshes ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuMaterials materials = Materials ?? throw new InvalidOperationException("Rendering is not initialized.");
        Instances instances = WorldInstances ?? throw new InvalidOperationException("Rendering is not initialized.");
        OcclusionBaker occlusion = Occlusion ?? throw new InvalidOperationException("Rendering is not initialized.");
        _frameCount++;
        bool isNew = !worldFrame.Domains.AsSpan().SequenceEqual(_domains.AsSpan());
        _domains = worldFrame.Domains;
        // What the renderers keep from the frames before shows the world that is gone.
        if (isNew)
            gpu.Flush();

        // An asset that no frame asked for since this time unloads. An unload keeps what the last frame asked for.
        double keepSinceSec = Interlocked.Exchange(ref _isUnloadAsked, false)
            ? _lastSec
            : frame.AppSec - Resources.AssetUnusedSec;
        _lastSec = frame.AppSec;
        // What is on the GPU from an asset whose file changed loads again, and stays in use until the new one is there.
        while (_changed.Reader.TryRead(out ulong changed))
        {
            gpu.Reload(changed);
        }

        textures.Update(frame, keepSinceSec);
        meshes.Update(frame, keepSinceSec);
        materials.Update(frame, keepSinceSec);
        if (frame.LacksResource)
            return null;

        while (_publisher.Reader.TryRead(out RendererChanges? changes))
        {
            instances.Apply(changes);
            _publisher.Return(changes);
        }

        instances.Prepare();
        if (!TryUpload(frame, out GpuWorld gpuWorld, worldFrame))
            return null;

        // A pass that draws the world's meshes reads the constants, and with them the buffers that they name.
        graph.Link(gpuWorld.Constants, gpuWorld.Vertices, gpuWorld.Instances, gpuWorld.Meshes, gpuWorld.Materials);

        // The occlusion of the vertices comes before the passes of the gems, which read it with the vertices.
        gpuWorld = gpuWorld with
        {
            PendingOcclusion = occlusion.Bake(frame, graph, gpuWorld),
        };

        CheckSettled();

        return gpuWorld;
    }

    /// <summary>
    /// The start of the frame: takes the screenshots and the cover, and fills the window with black.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        _sun = world.Sun;
        while (_asked.Reader.TryRead(out string? path))
        {
            _screenshots.Add(path);
        }

        _coverOpacity = world.Frame.CoverOpacity;
        _windowViews.Clear();
        _window = gpu.WindowTarget;
        if (_window.IsNone)
            return;

        FillBlack(graph, _window, RenderStage.Prepare);
    }

    /// <summary>
    /// Tells that <paramref name="what"/> failed in this frame. See <see cref="RenderFrame.Fail"/>.
    /// </summary>
    internal void Fail(RenderFailure kind, string what, string reason) => State.Fail(kind, what, reason);

    /// <summary>
    /// Publishes the world as it is after the hooks before Render of <paramref name="frame"/>, for the render thread
    /// to draw. Game thread.
    /// </summary>
    internal void Publish(World world, uint frame)
    {
        // With no GPU provider, nothing draws the world, but the frames still go to the render thread.
        if (_loadCover is { } cover)
        {
            _worldFrames.Back.Fill(world, cover.Opacity);
            _worldFrames.Publish();
            _publisher.Publish(world);
        }

        Frames.Publish(frame);
    }

    internal void Initialize(
        Resources gpu,
        GpuMeshes meshes,
        GpuTextures textures,
        GpuMaterials materials,
        GpuFailures failures,
        Assets assets,
        IFileSystem files,
        ViewSettings settings,
        UpscalingSettings upscaling,
        OutputSettings output,
        World world,
        EventCoordinator events,
        App app
    )
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(upscaling);
        ArgumentNullException.ThrowIfNull(output);

        Gpu = gpu;
        AssetStore = assets;
        Meshes = meshes;
        Textures = textures;
        Materials = materials;
        WorldFailures = failures;
        WorldInstances = new Instances(assets, meshes, materials, failures);
        Occlusion = new OcclusionBaker(assets);
        FileSystem = files;
        Events = events;
        Settings = settings;
        Upscaling = upscaling;
        Output = output;
        Graph.Gpu = gpu;
        _cover = DrawShaders.CreateFullscreen(assets, "Magic/Core/Output", "DrawCoverPixel");
        _output = DrawShaders.CreateFullscreen(assets, "Magic/Core/Output", "EncodeOutputPixel");
        Banner = new FailureBanner(assets, gpu);
        Track(DebugViews.Register(_depthView));
        _loadCover = new Cover(world, Frames, _threads, app, output);
        Track(world.Register(this));
        Track(world.Register(_loadCover));
        Track(events.Subscribe<ScreenshotRequested>(OnScreenshotRequested));
        Track(events.Subscribe<AssetChanged>(changed => _changed.Writer.TryWrite(changed.Id)));
    }

    /// <summary>
    /// Finalizes the shared graph and presents its commands when a GPU provider exists.
    /// </summary>
    internal void Render()
    {
        GpuCommands commands = Graph.Finish();
        Gpu?.Present(commands);
        Frames.MarkDrawn();
    }

    /// <summary>
    /// Unloads rendering resources.
    /// </summary>
    internal void Flush()
    {
        Graph.Gpu?.Flush();
        Volatile.Write(ref _isUnloadAsked, true);
    }

    /// <summary>
    /// Core's render steps, for the steps of the gems to run between.
    /// </summary>
    internal ImmutableArray<RenderStep> CreateSteps()
    {
        string gem = GemName.Of(typeof(Rendering));

        return
        [
            RenderStep.Of(this, gem),
            RenderStep.Into(this, gem),
            RenderStep.Of<ViewsInputs, RenderViews>(
                this,
                gem,
                static inputs => new(inputs.Get<GpuWorld>(), inputs.Find<CaptureViews>())
            ),
            RenderStep.Of<ViewInputs, RenderView>(
                this,
                gem,
                static inputs => new(inputs.Get<RenderViews>(), inputs.Get<GpuWorld>(), inputs.Find<TemporalJitter>())
            ),
            RenderStep.From<GpuWorld>(this, gem),
            RenderStep.From<ShowInputs>(
                this,
                gem,
                static inputs => new(inputs.Get<RenderViews>(), inputs.Get<RenderView>(), inputs.Get<Picture>())
            ),
        ];
    }

    /// <summary>
    /// The items of <paramref name="list"/> in <paramref name="array"/>, which grows to hold them, so a frame allocates
    /// nothing.
    /// </summary>
    private static ReadOnlyMemory<T> ToMemory<T>(List<T> list, ref T[] array)
    {
        if (array.Length < list.Count)
            array = new T[(int)BitOperations.RoundUpToPowerOf2((uint)list.Count)];

        list.CopyTo(array);

        return array.AsMemory(0, list.Count);
    }

    /// <summary>
    /// The half floats of <paramref name="pixels"/> as a PFM: its header, then each row's red, green and blue as
    /// 32-bit floats, from the bottom row up.
    /// </summary>
    private static byte[] ToPfm(ReadOnlyMemory<byte> pixels, int width, int height, float exposure)
    {
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"PF\n{width} {height}\n-1.0\n");
        byte[] file = new byte[header.Length + (width * height * 12)];
        header.CopyTo(file, 0);
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(pixels.Span);
        Span<float> floats = MemoryMarshal.Cast<byte, float>(file.AsSpan(header.Length));
        for (int y = 0; y < height; y++)
        {
            int row = (height - 1 - y) * width;
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    floats[(((y * width) + x) * 3) + c] = (float)halves[((row + x) * 4) + c] / exposure;
                }
            }
        }

        return file;
    }

    /// <summary>
    /// Where <paramref name="section"/> of a picture of the size <paramref name="picture"/> shows in a window of the
    /// size <paramref name="window"/>: the picture is as large as fits with its shape, in the middle of the window.
    /// </summary>
    private static Rectangle FitInWindow(Rectangle section, Size picture, Size window)
    {
        if (picture == window)
            return section;

        float scale = Math.Min((float)window.Width / picture.Width, (float)window.Height / picture.Height);
        float left = (window.Width - (picture.Width * scale)) / 2;
        float top = (window.Height - (picture.Height * scale)) / 2;

        return Rectangle.FromLTRB(
            (int)MathF.Round(left + (section.Left * scale)),
            (int)MathF.Round(top + (section.Top * scale)),
            (int)MathF.Round(left + (section.Right * scale)),
            (int)MathF.Round(top + (section.Bottom * scale))
        );
    }

    /// <summary>
    /// The texels of <paramref name="pixels"/> as an opaque RGBA texture.
    /// </summary>
    private static Texture ToTexture(ReadOnlyMemory<byte> pixels, TextureDescription shot)
    {
        bool isBgra = shot.Format is GpuFormat.B8G8R8A8Srgb or GpuFormat.B8G8R8A8Unorm;
        byte[] rgba = pixels.ToArray();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (isBgra)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

            rgba[i + 3] = byte.MaxValue;
        }

        return new Texture
        {
            Width = shot.Width,
            Height = shot.Height,
            Format = TextureFormat.Rgba8Srgb,
            Pixels = rgba,
            Levels = [new TextureLevel(shot.Width, shot.Height, 0, rgba.Length)],
            Import = new TextureImport { HasMipmaps = false, IsCompressed = false },
        };
    }

    async Task IHookIntoDomainLoading.OnDomainLoadingAsync(
        ImmutableArray<ImmutableArray<IComponent>> entities,
        CancellationToken cancel
    )
    {
        // What the entities draw starts to load now, and the loading screen waits until the models are on the GPU.
        HashSet<AssetHandle<Model>> drawn = [];
        foreach (ImmutableArray<IComponent> components in entities)
        {
            foreach (IComponent component in components)
            {
                if (component is RendererComponent renderer && renderer.Model != AssetHandle<Model>.None)
                    drawn.Add(renderer.Model);
            }
        }

        if (drawn.Count == 0)
            return;

        Assets assets = AssetStore ?? throw new InvalidOperationException("Rendering is not initialized.");
        await Task.WhenAll(drawn.Select(model => assets.LoadAsync(model, null, cancel))).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns when the new world's models, materials and textures are on the GPU, and its views have drawn a few
    /// frames, so the gems that blend over frames have settled.
    /// </summary>
    async Task IHookIntoDomainLoading.OnDomainArrivedAsync(CancellationToken cancel)
    {
        // The count of the settled frames starts once the render thread has the world that arrived: before that,
        // nothing of it waits for the GPU yet.
        await Frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
        TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _settled, settled)?.TrySetResult();
        using CancellationTokenRegistration stop = cancel.Register(() => settled.TrySetCanceled(cancel));
        await settled.Task.ConfigureAwait(false);
    }

    private void OnScreenshotRequested(ScreenshotRequested asked) => _asked.Writer.TryWrite(asked.Path);

    /// <summary>
    /// A buffer of <paramref name="rows"/>, which holds at least one row.
    /// </summary>
    private GpuBuffer GetRows<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> id, List<T> rows)
        where T : struct =>
        (Gpu ?? throw new InvalidOperationException("Rendering is not initialized.")).GetBuffer(
            frame,
            BufferDescription.CreateGrowing(id, (long)Math.Max(rows.Count, 1) * Unsafe.SizeOf<T>())
        );

    private void CheckSettled()
    {
        if (Volatile.Read(ref _settled) is not { } settled)
            return;

        GpuMeshes meshes = Meshes ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuTextures textures = Textures ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuMaterials materials = Materials ?? throw new InvalidOperationException("Rendering is not initialized.");
        bool isPending = meshes.PendingCount + textures.PendingCount + materials.PendingCount > 0;
        _settledFrames = isPending ? 0 : _settledFrames + 1;
        if (_settledFrames < SettleFrames)
            return;

        if (Interlocked.CompareExchange(ref _settled, null, settled) == settled)
            settled.TrySetResult();
    }

    private bool TryUpload(in RenderFrame frame, out GpuWorld world, WorldFrame worldFrame)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuMeshes meshes = Meshes ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuMaterials materials = Materials ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuFailures failures = WorldFailures ?? throw new InvalidOperationException("Rendering is not initialized.");
        Instances instancesState =
            WorldInstances ?? throw new InvalidOperationException("Rendering is not initialized.");
        world = default;
        GpuBuffer instances = GetRows(frame, Resources.Buffers.Instances, instancesState.Rows);
        GpuBuffer batches = GetRows(frame, Resources.Buffers.Batches, instancesState.BatchRows);
        GpuBuffer draws = GetRows(frame, Resources.Buffers.Draws, instancesState.Draws);
        GpuBuffer constants = gpu.GetBuffer(
            frame,
            new BufferDescription(Resources.Constants.World, Unsafe.SizeOf<WorldConstants>())
        );
        failures.Update(frame);
        if (frame.LacksResource)
            return false;

        WorldConstants row = new()
        {
            Vertices = meshes.Vertices.Id,
            Meshes = meshes.Meshes.Id,
            Instances = instances.Id,
            Materials = materials.Rows.Id,
            Failures = failures.Table.Id,
        };

        // The row changes only when a table is made again. A buffer that was made again holds no row.
        bool isRowSent = row == _sentRow && gpu.IsUploaded(constants);
        bool isSent =
            instancesState.Update(gpu, instances, batches, draws) && (isRowSent || gpu.Upload(constants, [row]));
        if (!isSent)
            return false;

        _sentRow = row;
        world = new GpuWorld
        {
            Constants = constants,
            Frame = worldFrame,
            Vertices = meshes.Vertices,
            Indices = meshes.Indices,
            Meshes = meshes.Meshes,
            Instances = instances,
            InstanceCount = instancesState.Rows.Count,
            MeshList = meshes.MeshList,
            MeshesVersion = meshes.Version,
            Materials = materials.Rows,
            Failures = failures.Table,
            Draws = draws,
            BatchRows = batches,
            Batches = ToMemory(instancesState.Batches, ref _batchArray),
            DrawCount = instancesState.Draws.Count,
            Sun = Sun.Pick(worldFrame.DirectionalLights),
            Illuminance = Sun.GetGroundIlluminance(worldFrame.DirectionalLights),
            FrameCount = _frameCount,
            MeshUses = ToMemory(instancesState.MeshUses, ref _meshUseArray),
            InstancesVersion = instancesState.Version,
            MovedVersion = instancesState.MovedVersion,
            MovedMin = instancesState.MovedMin,
            MovedMax = instancesState.MovedMax,
        };

        return true;
    }

    /// <summary>
    /// The views of this frame, as the views step found them.
    /// </summary>
    RenderViews? IRender<ViewsInputs, RenderViews>.Render(
        in RenderFrame frame,
        RenderGraph graph,
        in ViewsInputs input
    ) => MakeViews(input);

    private RenderViews? MakeViews(in ViewsInputs input)
    {
        UpscalingSettings upscaling = Upscaling ?? throw new InvalidOperationException("Rendering is not initialized.");
        (Size window, float renderScale) = GetPictureSize(upscaling);
        FindViews(input.World.Frame, window);
        if (input.Captures is { } captures)
            AddCaptureViews(captures.Views.Span);

        ForgetOtherCameras();

        return new RenderViews(_views.Count, window, renderScale, upscaling.Filter);
    }

    /// <summary>
    /// The view step: the depth and the row of one view.
    /// </summary>
    RenderView? IRender<ViewInputs, RenderView>.Render(in RenderFrame frame, RenderGraph graph, in ViewInputs input) =>
        MakeView(frame, input);

    private RenderView? MakeView(in RenderFrame frame, in ViewInputs input)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        ViewSettings settings = Settings ?? throw new InvalidOperationException("Rendering is not initialized.");
        ViewTarget target = _views[frame.View];
        uint frameCount = input.World.FrameCount;
        // A capture view draws at its own size, with no jitter: nothing resolves it.
        bool isCapture = target.CaptureOf is not null;
        TemporalJitter? jitterInput = isCapture ? null : input.Jitter;
        float scale = isCapture ? 1 : input.Views.RenderScale;
        Size size = new(
            Math.Max((int)MathF.Round(target.Size.Width * scale), 1),
            Math.Max((int)MathF.Round(target.Size.Height * scale), 1)
        );
        Vector2 jitter = jitterInput?.Offset ?? Vector2.Zero;
        float mipBias = jitterInput?.MipBias ?? 0;
        GpuTexture depth = gpu.GetTransientTexture(
            frame,
            new TextureDescription(
                Resources.Textures.Depth,
                size.Width,
                size.Height,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled | TextureUsages.CopySource
            )
        );
        if (frame.LacksResource)
            return null;

        ViewHistory history = _histories[frame.View];
        // The view has no frame before after a new size, a frame that did not draw it, a replaced world, a flush, and
        // when its index was another camera's, whose history the views step forgot.
        bool isReset = history.Size != size || !gpu.IsFrameBefore(history.Frame);
        ViewMatrices matrices = target.GetMatrices(size, jitter);
        // The jitter moves the projection by its pixels, right and down for a positive offset. With row vectors, the
        // third row multiplies the view z, which is the clip w: so this moves the NDC.
        Matrix4x4 clipFromView = matrices.ClipFromView;
        clipFromView.M31 += 2 * jitter.X / size.Width;
        clipFromView.M32 -= 2 * jitter.Y / size.Height;
        Matrix4x4 clipFromWorld = matrices.ViewFromWorld * clipFromView;
        Matrix4x4 unjitteredClipFromWorld = matrices.ClipFromWorld;
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(clipFromView, out Matrix4x4 viewFromClip);
        ViewHistory current = new(
            size,
            target.Entity,
            isCapture,
            matrices.ViewFromWorld,
            clipFromWorld,
            unjitteredClipFromWorld,
            clipFromView,
            gpu.Frame
        );
        ViewHistory previous = isReset ? current : history;
        // Bevy's Exposure::exposure: what the light is multiplied by at the EV100.
        float exposure = MathF.Pow(2, -settings.Exposure) / 1.2f;
        GpuView row = new()
        {
            ClipFromWorld = clipFromWorld,
            UnjitteredClipFromWorld = unjitteredClipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = matrices.WorldFromView,
            ViewFromWorld = matrices.ViewFromWorld,
            ClipFromView = clipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = previous.ViewFromWorld,
            PreviousClipFromWorld = previous.ClipFromWorld,
            PreviousUnjitteredClipFromWorld = previous.UnjitteredClipFromWorld,
            PreviousClipFromView = previous.ClipFromView,
            WorldPosition = matrices.Position,
            Exposure = exposure,
            Viewport = new Vector4(0, 0, size.Width, size.Height),
            Frustum = GpuFrustum.FromClipFromWorld(unjitteredClipFromWorld),
            Jitter = jitter,
            MipBias = mipBias,
            FrameCount = frameCount,
            RenderScale = scale,
            IsLightView = 0,
        };
        _histories[frame.View] = current;
        GpuBuffer view = gpu.GetConstants(frame, Resources.Constants.View, row);
        if (frame.LacksResource)
            return null;

        return new RenderView
        {
            Index = frame.View,
            Size = size,
            OutputSize = target.Size,
            Row = view,
            Depth = depth,
            Matrices = matrices,
            Exposure = exposure,
            FrameCount = frameCount,
            RenderTexture = target.RenderTexture,
            Section = target.Section,
            CaptureOf = target.CaptureOf,
        };
    }

    /// <summary>
    /// The size of the picture of the window's views, and the part of it that the world draws at
    /// (<see cref="UpscalingSettings.GetPictureSize"/>).
    /// </summary>
    private (Size Picture, float RenderScale) GetPictureSize(UpscalingSettings upscaling)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        ViewSettings settings = Settings ?? throw new InvalidOperationException("Rendering is not initialized.");
        if (gpu.WindowTarget.IsNone)
            return upscaling.GetPictureSize(settings, null);

        TextureDescription window = gpu.GetDescription(gpu.WindowTarget);

        return upscaling.GetPictureSize(settings, new Size(window.Width, window.Height));
    }

    /// <summary>
    /// Finds the views of the frame: each camera that draws into a render texture, then each that draws into the
    /// window, whose size is <paramref name="window"/>, the full window first, so a part of the window draws over it.
    /// With no camera for the window, one at the origin draws into it.
    /// </summary>
    private void FindViews(WorldFrame worldFrame, Size window)
    {
        GpuTextures textures = Textures ?? throw new InvalidOperationException("Rendering is not initialized.");
        _views.Clear();
        foreach ((Entity entity, Transform transform, Camera camera) in worldFrame.Cameras)
        {
            if (camera.Target.IsWindow)
                continue;

            (GpuTexture texture, TextureDescription description) = textures.GetRenderTarget(camera.Target.Texture);
            if (!texture.IsNone)
                _views.Add(
                    new ViewTarget(
                        entity,
                        transform,
                        camera,
                        new Size(description.Width, description.Height),
                        texture,
                        default
                    )
                );
        }

        int windowViews = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((Entity entity, Transform transform, Camera camera) in worldFrame.Cameras)
            {
                if (!camera.Target.IsWindow || camera.Target.Section == ScreenSection.Full != (pass == 0))
                    continue;

                Rectangle section = camera.Target.GetWindowPart(window);
                _views.Add(new ViewTarget(entity, transform, camera, section.Size, GpuTexture.None, section));
                windowViews++;
            }
        }

        if (windowViews == 0)
        {
            _views.Add(
                new ViewTarget(
                    default,
                    new Transform(),
                    new Camera(),
                    window,
                    GpuTexture.None,
                    new Rectangle(Point.Empty, window)
                )
            );
        }
    }

    /// <summary>
    /// Adds each view that a gem asked for after the views of the cameras, so that the camera's view whose shadows it
    /// uses draws first. A view of a camera that the frame does not draw is left out, and so is a view whose camera's
    /// index was another camera's in the frame before: the gem asked for it at that camera.
    /// </summary>
    private void AddCaptureViews(ReadOnlySpan<CaptureView> captures)
    {
        int cameraViews = _views.Count;
        foreach (CaptureView capture in captures)
        {
            if (capture.OfView < 0 || capture.OfView >= cameraViews || capture.Size.IsEmpty)
                continue;

            ViewTarget owner = _views[capture.OfView];
            if (capture.OfView >= _histories.Count || _histories[capture.OfView].Entity != owner.Entity)
                continue;

            Transform transform = new() { Position = capture.Position, Rotation = capture.Rotation };
            Camera camera = new() { FieldOfView = capture.FieldOfView, Near = owner.Camera.Near };
            _views.Add(
                new ViewTarget(owner.Entity, transform, camera, capture.Size, GpuTexture.None, default, capture.OfView)
            );
        }
    }

    /// <summary>
    /// Forgets what is kept for each view whose index was another camera's in the last frame that drew it. The index
    /// of a view moves when a camera before it comes or goes, and the gems keep what they hold for a view by its index.
    /// </summary>
    private void ForgetOtherCameras()
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        for (int i = 0; i < _views.Count; i++)
        {
            if (i == _histories.Count)
                _histories.Add(default);

            ViewHistory history = _histories[i];
            if (history == default)
                continue;

            if (history.Entity == _views[i].Entity && history.IsCapture == (_views[i].CaptureOf is not null))
                continue;

            _histories[i] = default;
            gpu.Flush(i);
        }
    }

    /// <summary>
    /// The show: what the view shows, into its render texture, or into its output texture and from there into its part
    /// of the window. It shows the display picture when a gem made one, else the picture in HDR, clamped. The debug
    /// view of the depth shows the view's depth.
    /// </summary>
    void IRenderFrom<ShowInputs>.Render(in RenderFrame frame, RenderGraph graph, in ShowInputs input) =>
        RenderShow(frame, graph, input);

    private void RenderShow(in RenderFrame frame, RenderGraph graph, in ShowInputs input)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        RenderView view = input.View;
        // The gem that asked for a capture view takes its picture: nothing shows it.
        if (view.CaptureOf is not null)
            return;

        // The light of the picture before the post effects, which an HDR screenshot saves.
        GpuTexture light = input.Picture.Hdr;
        (GpuTexture picture, OutputMode mode) = input.Picture switch
        {
            _ when frame.DebugView == _depthView => (view.Depth, OutputMode.Depth),
            { Display: { } display } => (display, input.Picture.Mode),
            _ => (light, OutputMode.Clamped),
        };
        // The output lives in the frame: the window and the screenshots of this frame take it.
        GpuTexture into = view.RenderTexture;
        if (into.IsNone)
        {
            into = gpu.GetTransientTexture(
                frame,
                new TextureDescription(
                    Resources.Textures.Output,
                    view.OutputSize.Width,
                    view.OutputSize.Height,
                    GpuFormat.R8G8B8A8Srgb,
                    TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.CopySource
                )
            );
        }

        OutputSettings settings = Output ?? throw new InvalidOperationException("Rendering is not initialized.");
        // A debug view shows its values as they are.
        bool isStyled = mode is OutputMode.Display or OutputMode.Clamped && frame.DebugView is null;
        OutputConstants row = new()
        {
            Source = picture.Id,
            Sampler = gpu.GetSampler(frame, Samplers.TrilinearClamp).Id,
            Mode = (uint)mode,
            Near = view.Matrices.Near,
            ColorBits = isStyled ? (uint)settings.ColorBits : 8,
            IsDithered = isStyled && settings.Dithering ? 1u : 0u,
        };
        if (isStyled)
        {
            ImmutableArray<Vector4> colors = settings.Encoded;
            row.PaletteCount = (uint)colors.Length;
            for (int i = 0; i < colors.Length; i++)
            {
                row.Palette[i] = colors[i];
            }
        }

        GpuBuffer constants = gpu.GetConstants(frame, Resources.Constants.OutputConstants, row);
        if (frame.LacksResource)
            return;

        graph
            .Draw(
                "Output",
                _output,
                new GpuRenderTargets
                {
                    Color = new GpuTarget { Texture = into, Load = TargetLoad.Discard },
                },
                new GpuConstants(constants.Id),
                RenderStage.Output
            )
            .Reads(picture, constants)
            .DrawTriangle(new Rectangle(Point.Empty, view.OutputSize));
        if (view.RenderTexture.IsNone)
        {
            _windowViews.Add((light, into, view.Section));
            _windowSize = input.Views.Window;
            _exposure = view.Exposure;
            if (!_window.IsNone)
            {
                TextureDescription window = gpu.GetDescription(_window);
                graph.Blit(
                    into,
                    _window,
                    FitInWindow(view.Section, _windowSize, new Size(window.Width, window.Height)),
                    input.Views.Filter == UpscalingFilter.Nearest ? TextureFilter.Nearest : TextureFilter.Linear,
                    RenderStage.Output
                );
            }
        }
    }

    /// <summary>
    /// The end of the frame: the screenshots, the cover of a load and the frame's failures, over the window.
    /// </summary>
    void IRender.Render(in RenderFrame frame, RenderGraph graph) => RenderEnd(frame, graph);

    private void RenderEnd(in RenderFrame frame, RenderGraph graph)
    {
        SaveScreenshots(frame, graph);

        // The pictures of this frame may be transient textures, which no later frame can read, also when a later
        // frame does not prepare.
        _windowViews.Clear();
        if (!_window.IsNone && _coverOpacity > 0)
        {
            // The cover is an off-white while the light that lights the world is a sun or a light alone above the
            // horizon, and black under a moon or at night.
            bool isDay =
                _sun is not { } light || (light.Mode != DirectionalLightMode.Moon && light.Illuminance != Vector3.Zero);
            Vector3 color = isDay ? new Vector3(0.93f, 0.92f, 0.9f) : Vector3.Zero;
            Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
            GpuBuffer cover = gpu.GetConstants(
                frame,
                Resources.Constants.Cover,
                new Vector4(color * _coverOpacity, _coverOpacity)
            );
            TextureDescription window = gpu.GetDescription(_window);
            if (!frame.LacksResource)
            {
                graph
                    .Draw(
                        "Cover",
                        _cover with
                        {
                            Blend = BlendMode.Alpha,
                        },
                        new GpuRenderTargets { Color = new GpuTarget { Texture = _window } },
                        new GpuConstants(cover.Id),
                        RenderStage.Cover
                    )
                    .Reads(cover)
                    .DrawTriangle(new Rectangle(0, 0, window.Width, window.Height));
            }
        }

        FailureBanner banner = Banner ?? throw new InvalidOperationException("Rendering is not initialized.");
        banner.Record(graph, frame);
    }

    /// <summary>
    /// Copies the window for each screenshot asked for, and writes it once the GPU is done. An HDR screenshot, and one
    /// without a window, puts the views of the window together itself. A screenshot that the frame cannot take goes
    /// behind the others, so a later frame tries it again and it holds none of them up.
    /// </summary>
    private void SaveScreenshots(in RenderFrame frame, RenderGraph graph)
    {
        if (_screenshots.Count == 0)
            return;

        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        string path = _screenshots[0];
        _screenshots.RemoveAt(0);
        bool isHdr = path.EndsWith(".pfm", StringComparison.OrdinalIgnoreCase);
        GpuTexture shot = isHdr || _window.IsNone ? ComposeWindow(frame, graph, isHdr) : _window;
        if (shot.IsNone)
        {
            _screenshots.Add(path);

            return;
        }

        TextureDescription description = gpu.GetDescription(shot);
        int texelBytes = isHdr ? 8 : 4;
        GpuBuffer readback = gpu.GetBuffer(
            frame,
            new BufferDescription(
                isHdr ? Resources.Buffers.HdrScreenshot : Resources.Buffers.Screenshot,
                (long)description.Width * description.Height * texelBytes,
                BufferUsages.Readback
            )
        );
        if (frame.LacksResource)
        {
            _screenshots.Add(path);

            return;
        }

        graph.ReadBack(shot, readback, RenderStage.Cover);
        SaveAsync(readback, path, description, isHdr, _exposure).FireAndForget();
    }

    /// <summary>
    /// Clears <paramref name="texture"/> to black, so a part that no view draws is black. The pass draws nothing: its
    /// clear writes zero. The window is opaque, and a screenshot keeps no alpha, so the zero alpha does not show.
    /// </summary>
    private void FillBlack(RenderGraph graph, GpuTexture texture, RenderStage stage) =>
        graph
            .Draw(
                "Window black",
                _cover,
                new GpuRenderTargets
                {
                    Color = new GpuTarget { Texture = texture, Load = TargetLoad.Clear },
                },
                default,
                stage
            )
            .DrawTriangle(Rectangle.Empty);

    /// <summary>
    /// Puts the light of each view of the window, or its output, in its part of one picture, as the window shows them.
    /// A part that no view draws is black.
    /// </summary>
    /// <returns>The picture, or none when no view draws into the window or it was not made.</returns>
    private GpuTexture ComposeWindow(in RenderFrame frame, RenderGraph graph, bool isHdr)
    {
        if (_windowViews.Count == 0)
            return GpuTexture.None;

        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        GpuTexture composed = gpu.GetTransientTexture(
            frame,
            new TextureDescription(
                isHdr ? Resources.Textures.HdrWindow : Resources.Textures.ComposedWindow,
                _windowSize.Width,
                _windowSize.Height,
                isHdr ? GpuFormat.R16G16B16A16Sfloat : GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource | TextureUsages.CopyDestination
            )
        );
        if (frame.LacksResource)
            return GpuTexture.None;

        FillBlack(graph, composed, RenderStage.Cover);
        foreach ((GpuTexture light, GpuTexture output, Rectangle section) in _windowViews)
        {
            graph.Blit(isHdr ? light : output, composed, section, TextureFilter.Linear, RenderStage.Cover);
        }

        return composed;
    }

    /// <summary>
    /// Writes what was read back to <paramref name="path"/> once the GPU is done with it. An HDR screenshot is a PFM
    /// of the light before the exposure. Another is the picture, opaque as the window shows it, through the gem that
    /// writes textures.
    /// </summary>
    private async Task SaveAsync(GpuBuffer readback, string path, TextureDescription shot, bool isHdr, float exposure)
    {
        Resources gpu = Gpu ?? throw new InvalidOperationException("Rendering is not initialized.");
        Result<ReadOnlyMemory<byte>> pixels = await gpu.ReadBackAsync(
                readback,
                0,
                shot.Width * shot.Height * (isHdr ? 8 : 4),
                CancellationToken.None
            )
            .ConfigureAwait(false);
        if (!pixels.Ok)
        {
            Log.Error($"The screenshot could not be read back: {pixels.Error}");

            return;
        }

        Result written;
        if (isHdr)
        {
            IFileSystem files = FileSystem ?? throw new InvalidOperationException("Rendering is not initialized.");
            written = await files
                .WriteAsync(path, ToPfm(pixels.Value, shot.Width, shot.Height, exposure), CancellationToken.None)
                .ConfigureAwait(false);
        }
        else
        {
            Assets assets = AssetStore ?? throw new InvalidOperationException("Rendering is not initialized.");
            written = await assets
                .ExportAsync(ToTexture(pixels.Value, shot), path, includesDefaults: false, null, CancellationToken.None)
                .ConfigureAwait(false);
        }
        if (written.Ok)
        {
            EventCoordinator events = Events ?? throw new InvalidOperationException("Rendering is not initialized.");
            events.Publish(new ScreenshotSaved(path));
        }
        else
            Log.Error($"The screenshot could not be written: {written.Error}");
    }

    /// <summary>
    /// A view of the frame as the views step found it: its camera and the entity of that camera, the size it goes out
    /// at, its render texture or its part of the window, and for a capture view the camera's view whose shadows and
    /// light it uses. A capture view has the entity of that view's camera.
    /// </summary>
    private readonly record struct ViewTarget(
        Entity Entity,
        Transform Transform,
        Camera Camera,
        Size Size,
        GpuTexture RenderTexture,
        Rectangle Section,
        int? CaptureOf = null
    )
    {
        public ViewMatrices GetMatrices(Size size, Vector2 jitter)
        {
            // The camera looks along its +Z, without scale.
            Matrix4x4 worldFromCamera =
                Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Transform.Rotation))
                * Matrix4x4.CreateTranslation(Transform.Position);
            Matrix4x4.Invert(worldFromCamera, out Matrix4x4 viewFromWorld);
            Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);

            float fieldOfView = Camera.FieldOfView * (MathF.PI / 180);
            Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(
                fieldOfView,
                size.Width / (float)size.Height,
                Camera.Near
            );

            return new ViewMatrices(
                viewFromWorld,
                worldFromView,
                clipFromView,
                viewFromWorld * clipFromView,
                Transform.Position,
                Camera.Near,
                fieldOfView,
                jitter
            );
        }
    }

    /// <summary>
    /// What a view keeps from its last frame: its size, its camera, whether it was a capture view, its matrices for the
    /// motion, and the frame that it drew in, as <see cref="Resources.Frame"/> counts it.
    /// </summary>
    private readonly record struct ViewHistory(
        Size Size,
        Entity Entity,
        bool IsCapture,
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromWorld,
        Matrix4x4 UnjitteredClipFromWorld,
        Matrix4x4 ClipFromView,
        ulong Frame
    );
}

/// <summary>
/// What the views step takes: the frame's world, and the views that gems ask for.
/// </summary>
internal readonly record struct ViewsInputs(GpuWorld World, CaptureViews? Captures);

/// <summary>
/// What the view step takes: the frame's views and world, and the jitter that a gem that resolves asks for.
/// </summary>
internal readonly record struct ViewInputs(RenderViews Views, GpuWorld World, TemporalJitter? Jitter);

/// <summary>
/// What the output's show takes for one view: the frame's views, the view and its picture.
/// </summary>
internal readonly record struct ShowInputs(RenderViews Views, RenderView View, Picture Picture);
