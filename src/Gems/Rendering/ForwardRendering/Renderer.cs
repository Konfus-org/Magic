using System.Collections.Immutable;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Graphics;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using RendererComponent = Magic.Ecs.Components.Renderer;

namespace Magic.ForwardRendering;

/// <summary>
/// The forward renderer: it keeps the world on the GPU, makes the views, draws and lights each view, and shows its
/// picture in the window or a render texture.
/// </summary>
/// <remarks>
/// <para>
/// It has five render steps: the scene, once a frame; the view, the draw and the output, once for each view; and the
/// banner, once a frame, last. The gem that culls makes the draws that the draw step draws, between the view and the
/// draw. The gems of the light and the post effects plug in through the records that the steps take.
/// </para>
/// <para>
/// <see cref="Publish"/> hands the world from the game thread through a mailbox. The steps run on the render thread.
/// </para>
/// </remarks>
public sealed class Renderer
    : Disposable,
        IRenderInto<(RenderViews, GpuScene)>,
        IRender<ViewInputs, ForwardView>,
        IRender<DrawInputs, LitPicture>,
        IRenderFrom<OutputInputs>,
        IRender,
        IHookIntoDomainLoading
{
    /// <summary>
    /// The frames that a new world draws with all it needs before it counts as settled.
    /// </summary>
    private const int SettleFrames = 30;

    /// <summary>
    /// The part of the adapted middle grey that the ambient floor is, when it follows the eye's adaptation
    /// (<see cref="ForwardRenderingSettings.IsAmbientFloorAdapted"/>).
    /// </summary>
    private const float AdaptedAmbientFloor = 0.15f;

    /// <summary>
    /// The renderer's debug views, which it registered with Core's.
    /// </summary>
    private readonly ForwardDebugViews _debugViews;

    private readonly ForwardRenderingSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly AssetManager _assets;

    private readonly Mailbox<SceneFrame> _frames = new();

    /// <summary>
    /// The shapes of the models of the convex volumes.
    /// </summary>
    private readonly ConvexHulls _hulls;

    private readonly Models _models;

    private readonly Textures _textures;

    private readonly Materials _materials;

    private readonly PointEffects _pointEffects;

    private readonly CameraEffects _cameraEffects;

    /// <summary>
    /// The module of the point effect that scales the sky's light.
    /// </summary>
    private readonly Handle<Shader> _skyOcclusionEffect;

    /// <summary>
    /// The module of the point effect that sets the ambient light.
    /// </summary>
    private readonly Handle<Shader> _ambientEffect;

    private readonly Output _output;

    private readonly FailureBanner _banner;

    private readonly Passes _passes;

    private readonly RendererPublisher _publisher = new();

    private readonly Instances _instances;

    private readonly Failures _failures;

    /// <summary>
    /// The views of this frame, as the scene step found them.
    /// </summary>
    private readonly List<ViewTarget> _views = [];

    /// <summary>
    /// What each view keeps from its last frame, by its index.
    /// </summary>
    private readonly List<ViewHistory> _histories = [];

    private readonly List<Clusters> _clusters = [];

    /// <summary>
    /// The targets of each view in this frame, which the view step makes for the draw step.
    /// </summary>
    private readonly List<ViewTextures> _targets = [];

    private readonly List<GpuClusteredLight> _lightRows = [];

    private readonly List<SceneLight> _lights = [];

    private SceneBatch[] _batchArray = [];

    private SceneMeshUse[] _meshUseArray = [];

    private SceneLight[] _lightArray = [];

    private ImmutableArray<Handle<Domain>> _domains = [];

    private uint _frameCount;

    private TaskCompletionSource? _settled;

    private int _settledFrames;

    private readonly EventCoordinator _events;

    private bool _hasDrawn;

    internal Renderer(
        ForwardRenderingSettings settings,
        IShaderCompiler compiler,
        IGraphicsApi gpu,
        AssetManager assets,
        Files.IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews
    )
    {
        _debugViews = new ForwardDebugViews(debugViews);
        Track(_debugViews);
        _events = events;
        _settings = settings;
        _gpu = gpu;
        _assets = assets;
        _models = new Models(assets, gpu);
        _textures = new Textures(assets, gpu);
        _failures = new Failures(gpu);
        _materials = new Materials(assets, gpu, compiler, _textures, _failures);
        _pointEffects = new PointEffects(gpu, _materials);
        _cameraEffects = new CameraEffects(gpu, _materials);
        _skyOcclusionEffect = assets.Find<Shader>("Shaders/ForwardRendering/SkyOcclusionEffect.slang");
        _hulls = new ConvexHulls(assets);
        _ambientEffect = assets.Find<Shader>("Shaders/ForwardRendering/AmbientEffect.slang");
        _instances = new Instances(assets, _models, _materials, _failures);
        _output = new Output(assets, gpu, _textures, files);
        _banner = new FailureBanner(assets, gpu);
        Track(_banner);
        _passes = new Passes(assets, gpu);
    }

    /// <summary>
    /// The light that lights the world in the last frame, as the console's <c>query ForwardRendering.Sun</c> reads it.
    /// </summary>
    internal SceneSun? Sun { get; private set; }

    /// <summary>
    /// Hands the world as it is after this frame's hooks to the render thread. Game thread.
    /// </summary>
    public void Publish(in Frame frame, World world)
    {
        _frames.Back.Fill(world, _hulls);
        _frames.Publish();
        _publisher.Publish(world);
        _output.Ask(frame);
    }

    public async Task OnDomainLoadingAsync(
        ImmutableArray<ImmutableArray<IComponent>> entities,
        CancellationToken cancel
    )
    {
        // What the entities draw starts to load now, and the loading screen waits until the models are on the GPU.
        HashSet<Handle<Model>> models = [];
        foreach (ImmutableArray<IComponent> components in entities)
        {
            foreach (IComponent component in components)
            {
                if (component is RendererComponent renderer && renderer.Model != Handle<Model>.None)
                    models.Add(renderer.Model);
            }
        }

        await Task.WhenAll(models.Select(model => _assets.LoadAsync(model, null, cancel))).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns when the new world's models, materials and textures are on the GPU, and its views have drawn a few
    /// frames, so the gems that blend over frames have settled.
    /// </summary>
    public Task OnDomainArrivedAsync(CancellationToken cancel)
    {
        TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _settled, settled)?.TrySetResult();
        cancel.Register(() => settled.TrySetCanceled(cancel));

        return settled.Task;
    }

    /// <summary>
    /// The scene step: puts the world on the GPU and finds the views of the frame.
    /// </summary>
    public (RenderViews, GpuScene)? Render(in RenderFrame frame, RenderGraph graph)
    {
        if (_frames.TakeNewest() is not { } scene)
            return null;

        _frameCount++;
        bool isWorldNew = !scene.Domains.AsSpan().SequenceEqual(_domains.AsSpan());
        _domains = scene.Domains;
        _textures.Update(graph);
        if (!_models.Update(graph, out string? error) || !_materials.Update(graph, out error))
        {
            frame.Fail(RenderFailure.Resource, "The world is not on the GPU", error ?? string.Empty);

            return null;
        }

        Sun = Lights.PickSun(scene.DirectionalLights);
        FindViews(scene);
        CollectLights(scene);
        _pointEffects.Collect(scene);
        _cameraEffects.Collect(scene);
        while (_publisher.Reader.TryRead(out RendererChanges? changes))
        {
            _instances.Apply(changes);
            _publisher.Return(changes);
        }

        _instances.Prepare();
        _output.Prepare(scene, graph, frame);
        if (!TryUpload(graph, out GpuScene gpuScene, scene, isWorldNew))
        {
            frame.Fail(RenderFailure.Resource, "The world is not on the GPU", "a scene buffer was not made.");

            return null;
        }

        CheckSettled();

        return (new RenderViews(_views.Count), gpuScene);
    }

    /// <summary>
    /// The view step: the targets and the row of one view.
    /// </summary>
    public ForwardView? Render(in RenderFrame frame, RenderGraph graph, in ViewInputs input)
    {
        ViewTarget target = _views[frame.View];
        while (_histories.Count <= frame.View)
        {
            _histories.Add(default);
            _clusters.Add(new Clusters());
            _targets.Add(default);
        }

        float scale = input.Jitter?.RenderScale ?? GetRenderScale(target.Size);
        Size size = new(
            Math.Max((int)MathF.Round(target.Size.Width * scale), 1),
            Math.Max((int)MathF.Round(target.Size.Height * scale), 1)
        );
        Vector2 jitter = input.Jitter?.Offset ?? Vector2.Zero;
        float mipBias = input.Jitter?.MipBias ?? 0;
        Result<ViewTextures> textures = _passes.GetTargets(frame.View, size);
        if (!textures.Ok)
        {
            frame.Fail(RenderFailure.Resource, "A view's targets were not made", textures.Error);

            return null;
        }

        _targets[frame.View] = textures.Value;
        ViewHistory history = _histories[frame.View];
        bool isReset = history.Size != size || input.Scene.IsWorldNew || history.FrameCount + 1 != _frameCount;
        ViewMatrices matrices = target.GetMatrices(size, jitter);
        Matrix4x4 unjitteredClipFromView = matrices.ClipFromView;
        Matrix4x4 clipFromView = Views.Jitter(unjitteredClipFromView, jitter, size);
        Matrix4x4 clipFromWorld = matrices.ViewFromWorld * clipFromView;
        Matrix4x4 unjitteredClipFromWorld = matrices.ViewFromWorld * unjitteredClipFromView;
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(clipFromView, out Matrix4x4 viewFromClip);
        ViewHistory previous = isReset
            ? new ViewHistory(size, matrices.ViewFromWorld, clipFromWorld, unjitteredClipFromWorld, clipFromView, 0)
            : history;
        float exposure = Views.GetExposure(_settings.Ev100);
        FrustumPlanes frustum = Views.GetFrustum(unjitteredClipFromWorld);
        ViewPointEffects pointEffects = _pointEffects.Upload(graph, frame.View, frustum, out string? error);
        if (error is not null)
            frame.Fail(RenderFailure.Resource, "The effects of the volumes are not applied", error);

        ViewCameraEffects cameraEffects = _cameraEffects.Upload(graph, frame.View, matrices.Position, out error);
        if (error is not null)
            frame.Fail(RenderFailure.Resource, "The pixel and camera effects are not applied", error);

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
            Frustum = frustum,
            Jitter = jitter,
            MipBias = mipBias,
            FrameCount = _frameCount,
            SkyOcclusionEffects = pointEffects.Find(_skyOcclusionEffect),
            AmbientEffects = pointEffects.Find(_ambientEffect),
        };
        _histories[frame.View] = new ViewHistory(
            size,
            matrices.ViewFromWorld,
            clipFromWorld,
            unjitteredClipFromWorld,
            clipFromView,
            _frameCount
        );
        Result<GpuBuffer> view = _gpu.GetBuffer(new BufferDescription("View", Marshal.SizeOf<GpuView>()), frame.View);
        if (!view.Ok || !graph.Upload(view.Value, [row]))
        {
            frame.Fail(
                RenderFailure.Resource,
                "A view's row was not made",
                view.Ok ? "no room to upload." : view.Error
            );

            return null;
        }

        return new ForwardView
        {
            Index = frame.View,
            Size = size,
            OutputSize = target.Size,
            View = view.Value,
            Depth = textures.Value.Depth,
            Normals = textures.Value.Normals,
            Motion = textures.Value.Motion,
            DeferredBase = textures.Value.DeferredBase,
            DeferredProperties = textures.Value.DeferredProperties,
            Color = textures.Value.Color,
            Matrices = matrices with { ClipFromWorld = unjitteredClipFromWorld, Jitter = jitter },
            Exposure = exposure,
            IsReset = isReset,
            FrameCount = _frameCount,
            PointEffects = pointEffects,
            CameraEffects = cameraEffects,
        };
    }

    /// <summary>
    /// The draw step: the prepass, the opaque, transmissive and transparent passes of one view.
    /// </summary>
    public LitPicture? Render(in RenderFrame frame, RenderGraph graph, in DrawInputs input)
    {
        ForwardView view = input.View;
        GpuScene scene = input.Scene;
        Clusters clusters = _clusters[view.Index];
        FrustumPlanes frustum = Views.GetFrustum(view.Matrices.ClipFromWorld);
        clusters.Assign(
            view.Matrices.ViewFromWorld,
            view.Matrices.ClipFromView,
            new Vector2(view.Size.Width, view.Size.Height),
            frustum.AsSpan(),
            CollectionsMarshal.AsSpan(_lights)
        );
        float ambientFloor = _settings.IsAmbientFloorAdapted ? AdaptedAmbientFloor : _settings.AmbientFloor;
        Result<GpuBuffer> lights = _passes.UploadLights(
            graph,
            view,
            clusters,
            scene,
            Sun,
            input.Shadows,
            _settings.AmbientLuminance,
            new Vector4(
                _settings.AmbientFloorColor.R * ambientFloor,
                _settings.AmbientFloorColor.G * ambientFloor,
                _settings.AmbientFloorColor.B * ambientFloor,
                _settings.IsAmbientFloorAdapted ? 1 : 0
            ),
            _settings.IsAmbientFloorAdapted ? input.Exposure : null
        );
        if (!lights.Ok)
        {
            frame.Fail(RenderFailure.Resource, "A view's lights were not made", lights.Error);

            return null;
        }

        Result<GpuTexture> contactShadows = _passes.DrawContactShadows(graph, view, Sun, _targets[view.Index]);
        if (!contactShadows.Ok)
            frame.Fail(RenderFailure.Pass, "Contact shadows are not drawn", contactShadows.Error);

        GpuTexture contactMask = contactShadows.Ok ? contactShadows.Value : GpuTexture.None;
        ForwardConstants constants = new()
        {
            View = view.View.Id,
            Lights = lights.Value.Id,
            Scene = scene.Constants.Id,
            DebugView = _debugViews.Get(frame.DebugView)?.ShaderView ?? 0,
            Shadows = input.Shadows?.Constants.Id ?? 0,
            AmbientOcclusion = input.Occlusion?.Constants.Id ?? 0,
            Environment = input.SkyLight?.Constants.Id ?? 0,
            SkyOcclusion = input.SkyOcclusion?.Constants.Id ?? 0,
            Reflections = input.Reflections?.Constants.Id ?? 0,
            ContactShadows = contactMask.Id,
            FrameCount = view.FrameCount,
            TimeSec = (float)frame.AppSec,
            InstanceSlots = input.Draws.Slots.Id,
        };
        Result<GpuBuffer> drawn = _passes.Draw(
            graph,
            view,
            scene,
            input,
            constants,
            lights.Value,
            _instances,
            contactMask,
            _targets[view.Index]
        );
        if (!drawn.Ok)
        {
            frame.Fail(RenderFailure.Pass, "A view is not drawn", drawn.Error);

            return null;
        }

        return new LitPicture(view.Color);
    }

    /// <summary>
    /// The output step: the view's picture into its part of the window or its render texture.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in OutputInputs input)
    {
        ViewTarget target = _views[input.View.Index];
        Result shown = _output.Show(graph, input, target, _settings, _debugViews.Get(frame.DebugView));
        if (!shown.Ok)
        {
            frame.Fail(RenderFailure.Pass, "A view is not shown", shown.Error);
            return;
        }

        // The console's wait drawn holds until the first view is shown, as dev's renderer told it.
        if (!_hasDrawn)
        {
            _hasDrawn = true;
            _events.Publish(new FirstFrameDrawn());
        }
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
    /// The power of two at or above <paramref name="bytes"/>, so that a buffer seldom grows.
    /// </summary>
    private static long RoundUp(long bytes) => (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes, 256));

    /// <summary>
    /// The banner step: the cover of a load and the frame's failures, over the window.
    /// </summary>
    void IRender.Render(in RenderFrame frame, RenderGraph graph)
    {
        _output.Finish(graph, Sun);
        _banner.Record(graph, frame, _debugViews.Get(frame.DebugView)?.Kind == ForwardDebugKind.BannerFont);
    }

    private void CheckSettled()
    {
        if (Volatile.Read(ref _settled) is not { } settled)
            return;

        bool isPending = _models.PendingCount + _textures.PendingCount + _materials.PendingCount > 0;
        _settledFrames = isPending ? 0 : _settledFrames + 1;
        if (_settledFrames < SettleFrames)
            return;

        if (Interlocked.CompareExchange(ref _settled, null, settled) == settled)
            settled.TrySetResult();
    }

    private float GetRenderScale(Size output)
    {
        if (_settings.RenderScale > 0)
            return Math.Min(_settings.RenderScale, 1);

        // At 0: the largest size that fits in 1920 by 1080.
        return Math.Min(1, Math.Min(1920f / output.Width, 1080f / output.Height));
    }

    /// <summary>
    /// Finds the views of the frame: each camera that draws into a render texture, then each that draws into the
    /// window, the full window first, so a part of the window draws over it. With no camera for the window, one at
    /// the origin draws into it.
    /// </summary>
    private void FindViews(SceneFrame scene)
    {
        _views.Clear();
        Size window = _output.GetWindowSize(_settings);
        foreach ((Transform transform, Camera camera) in scene.Cameras)
        {
            if (camera.Target.IsWindow)
                continue;

            (GpuTexture texture, TextureDescription description) = _textures.GetRenderTarget(camera.Target.Texture);
            if (!texture.IsNone)
                _views.Add(
                    new ViewTarget(transform, camera, new Size(description.Width, description.Height), texture, default)
                );
        }

        int windowViews = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((Transform transform, Camera camera) in scene.Cameras)
            {
                if (!camera.Target.IsWindow || camera.Target.Section == ScreenSection.Full != (pass == 0))
                    continue;

                Rectangle section = Views.GetSection(camera.Target.Section, window);
                _views.Add(new ViewTarget(transform, camera, section.Size, GpuTexture.None, section));
                windowViews++;
            }
        }

        if (windowViews == 0)
        {
            _views.Add(
                new ViewTarget(
                    new Transform(),
                    new Camera(),
                    window,
                    GpuTexture.None,
                    new Rectangle(Point.Empty, window)
                )
            );
        }
    }

    private void CollectLights(SceneFrame scene)
    {
        _lightRows.Clear();
        _lights.Clear();
        foreach ((Transform transform, PointLight light) in scene.PointLights)
        {
            (GpuClusteredLight row, SceneLight seen) = Lights.ToPoint(transform, light);
            _lightRows.Add(row);
            _lights.Add(seen);
        }

        foreach ((Transform transform, SpotLight light) in scene.SpotLights)
        {
            (GpuClusteredLight row, SceneLight seen) = Lights.ToSpot(transform, light);
            _lightRows.Add(row);
            _lights.Add(seen);
        }
    }

    private bool TryUpload(RenderGraph graph, out GpuScene scene, SceneFrame frame, bool isWorldNew)
    {
        scene = default;
        int instanceBytes = Marshal.SizeOf<GpuInstance>();
        Result<GpuBuffer> instances = _gpu.GetBuffer(
            new BufferDescription("Instances", RoundUp((long)Math.Max(_instances.Rows.Count, 1) * instanceBytes))
        );
        Result<GpuBuffer> batches = _gpu.GetBuffer(
            new BufferDescription(
                "Batches",
                RoundUp((long)Math.Max(_instances.BatchRows.Count, 1) * Marshal.SizeOf<GpuBatch>())
            )
        );
        Result<GpuBuffer> groups = _gpu.GetBuffer(
            new BufferDescription(
                "Draw groups",
                RoundUp((long)Math.Max(_instances.GroupMeshes.Count, 1) * sizeof(uint))
            )
        );
        Result<GpuBuffer> lights = _gpu.GetBuffer(
            new BufferDescription(
                "Lights",
                RoundUp((long)Math.Max(_lightRows.Count, 1) * Marshal.SizeOf<GpuClusteredLight>())
            )
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(new BufferDescription("Scene", Marshal.SizeOf<SceneConstants>()));
        if (!Result.FindFailure(instances, batches, groups, lights, constants).Ok || !_failures.Update(graph))
            return false;

        SceneConstants row = new()
        {
            Vertices = _models.Vertices.Id,
            Indices = _models.Indices.Id,
            Meshes = _models.Meshes.Id,
            Instances = instances.Value.Id,
            Materials = _materials.Rows.Id,
            InstanceCount = (uint)_instances.Rows.Count,
            MeshCount = (uint)_models.MeshCount,
            FrameCount = _frameCount,
            Failures = _failures.Table.Id,
        };
        bool isSent =
            _instances.Update(graph, instances.Value, batches.Value)
            && graph.Upload(lights.Value, CollectionsMarshal.AsSpan(_lightRows))
            && graph.Upload(groups.Value, CollectionsMarshal.AsSpan(_instances.GroupMeshes))
            && graph.Upload(constants.Value, [row]);
        if (!isSent)
            return false;

        int draws = 0;
        foreach (SceneBatch batch in _instances.Batches)
        {
            draws += batch.MaxDraws;
        }

        scene = new GpuScene
        {
            Constants = constants.Value,
            Vertices = _models.Vertices,
            Indices = _models.Indices,
            Meshes = _models.Meshes,
            Instances = instances.Value,
            InstanceCount = _instances.Rows.Count,
            MeshList = _models.MeshList,
            Materials = _materials.Rows,
            Failures = _failures.Table,
            Groups = groups.Value,
            BatchRows = batches.Value,
            Batches = ToMemory(_instances.Batches, ref _batchArray),
            DrawCount = draws,
            Lights = lights.Value,
            LightList = ToMemory(_lights, ref _lightArray),
            Sun = Sun,
            Sky = frame.Sky is { } sky ? new SceneSky(sky.Material, sky.Brightness) : null,
            FrameCount = _frameCount,
            IsWorldNew = isWorldNew,
            MeshUses = ToMemory(_instances.MeshUses, ref _meshUseArray),
            InstancesVersion = _instances.Version,
            MovedVersion = _instances.MovedVersion,
            MovedMin = _instances.MovedMin,
            MovedMax = _instances.MovedMax,
        };

        return true;
    }

    /// <summary>
    /// What a view keeps from its last frame: its size, its matrices for the motion vectors, and the frame it drew.
    /// </summary>
    private readonly record struct ViewHistory(
        Size Size,
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromWorld,
        Matrix4x4 UnjitteredClipFromWorld,
        Matrix4x4 ClipFromView,
        uint FrameCount
    );
}

/// <summary>
/// A view of the frame as the scene step found it: its camera, the size it goes out at, and its render texture or its
/// part of the window.
/// </summary>
internal readonly record struct ViewTarget(
    Transform Transform,
    Camera Camera,
    Size Size,
    GpuTexture RenderTexture,
    Rectangle Section
)
{
    public ViewMatrices GetMatrices(Size size, Vector2 jitter)
    {
        Matrix4x4 viewFromWorld = Views.CreateViewFromWorld(Transform);
        Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);
        float fieldOfView = Camera.FieldOfView * (MathF.PI / 180);
        Matrix4x4 clipFromView = Views.CreateProjection(fieldOfView, size.Width / (float)size.Height, Camera.Near);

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
/// What the view step takes: the frame's views and scene, and the jitter that a temporal gem asks for.
/// </summary>
public readonly record struct ViewInputs(RenderViews Views, GpuScene Scene, TemporalJitter? Jitter);

/// <summary>
/// What the draw step takes: the view, the scene, the draws that the culling kept, and what the gems of the light
/// made for the view.
/// </summary>
public readonly record struct DrawInputs(
    ForwardView View,
    GpuScene Scene,
    DrawLists Draws,
    ShadowMaps? Shadows,
    AmbientOcclusion? Occlusion,
    SkyLight? SkyLight,
    SkyOcclusion? SkyOcclusion,
    ScreenSpaceReflections? Reflections,
    Impostors? Impostors,
    AdaptedExposure? Exposure
);

/// <summary>
/// What the output step takes: the view, its lit picture, and what the temporal and post effects gems made of it.
/// </summary>
public readonly record struct OutputInputs(
    ForwardView View,
    LitPicture Lit,
    ResolvedPicture? Resolved,
    DisplayPicture? Display
);
