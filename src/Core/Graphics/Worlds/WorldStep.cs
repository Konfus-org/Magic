using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Ecs;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Threading;
using Magic.Worlds;
using RendererComponent = Magic.Ecs.Components.Renderer;

namespace Magic.Graphics.Worlds;

/// <summary>
/// Core's world step: it puts the world on the GPU once a frame, as the <see cref="GpuWorld"/> that the renderers
/// take.
/// </summary>
/// <remarks>
/// <see cref="Publish"/> hands the world from the game thread through a mailbox. The step runs on the render thread.
/// Core makes it when a gem provides the GPU.
/// </remarks>
internal sealed class WorldStep(
    Resources gpu,
    GpuMeshes meshes,
    GpuTextures textures,
    GpuMaterials materials,
    GpuFailures failures,
    Assets assets
) : IRenderInto<GpuWorld>, IHookIntoDomainLoading
{
    /// <summary>
    /// The frames that a new world draws with all it needs before it counts as settled.
    /// </summary>
    private const int SettleFrames = 30;

    private readonly Mailbox<WorldFrame> _frames = new();

    private readonly RendererPublisher _publisher = new();

    private readonly Instances _instances = new(assets, meshes, materials, failures);

    private readonly OcclusionBaker _occlusion = new(assets);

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

    /// <summary>
    /// Hands the world as it is after this frame's hooks to the render thread. Game thread.
    /// </summary>
    public void Publish(World world)
    {
        _frames.Back.Fill(world);
        _frames.Publish();
        _publisher.Publish(world);
    }

    /// <summary>
    /// Makes the next frame unload the copy on the GPU of each model, texture and material row that the frame before
    /// did not ask for. Call it on any thread.
    /// </summary>
    public void UnloadUnused() => Volatile.Write(ref _isUnloadAsked, true);

    public async Task OnDomainLoadingAsync(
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

        await Task.WhenAll(drawn.Select(model => assets.LoadAsync(model, null, cancel))).ConfigureAwait(false);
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

    public GpuWorld? Render(in RenderFrame frame, RenderGraph graph)
    {
        if (_frames.TakeNewest() is not { } worldFrame)
            return null;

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
        textures.Update(frame, keepSinceSec);
        meshes.Update(frame, keepSinceSec);
        materials.Update(frame, graph, keepSinceSec);
        if (frame.LacksResource)
            return null;

        while (_publisher.Reader.TryRead(out RendererChanges? changes))
        {
            _instances.Apply(changes);
            _publisher.Return(changes);
        }

        _instances.Prepare();
        if (!TryUpload(frame, out GpuWorld gpuWorld, worldFrame))
            return null;

        // A pass that draws the world's meshes reads the constants, and with them the buffers that they name.
        graph.Link(gpuWorld.Constants, gpuWorld.Vertices, gpuWorld.Instances, gpuWorld.Meshes, gpuWorld.Materials);

        // The occlusion of the vertices comes before the passes of the gems, which read it with the vertices.
        gpuWorld = gpuWorld with
        {
            PendingOcclusion = _occlusion.Bake(frame, graph, gpuWorld),
        };

        CheckSettled();

        return gpuWorld;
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
    /// A buffer of <paramref name="rows"/>, which holds at least one row.
    /// </summary>
    private GpuBuffer GetRows<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> id, List<T> rows)
        where T : struct =>
        gpu.GetBuffer(frame, BufferDescription.CreateGrowing(id, (long)Math.Max(rows.Count, 1) * Unsafe.SizeOf<T>()));

    private void CheckSettled()
    {
        if (Volatile.Read(ref _settled) is not { } settled)
            return;

        bool isPending = meshes.PendingCount + textures.PendingCount + materials.PendingCount > 0;
        _settledFrames = isPending ? 0 : _settledFrames + 1;
        if (_settledFrames < SettleFrames)
            return;

        if (Interlocked.CompareExchange(ref _settled, null, settled) == settled)
            settled.TrySetResult();
    }

    private bool TryUpload(in RenderFrame frame, out GpuWorld world, WorldFrame worldFrame)
    {
        world = default;
        GpuBuffer instances = GetRows(frame, Resources.Buffers.Instances, _instances.Rows);
        GpuBuffer batches = GetRows(frame, Resources.Buffers.Batches, _instances.BatchRows);
        GpuBuffer draws = GetRows(frame, Resources.Buffers.Draws, _instances.Draws);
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
        bool isSent = _instances.Update(gpu, instances, batches, draws) && (isRowSent || gpu.Upload(constants, [row]));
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
            InstanceCount = _instances.Rows.Count,
            MeshList = meshes.MeshList,
            MeshesVersion = meshes.Version,
            Materials = materials.Rows,
            Failures = failures.Table,
            Draws = draws,
            BatchRows = batches,
            Batches = ToMemory(_instances.Batches, ref _batchArray),
            DrawCount = _instances.Draws.Count,
            Sun = Sun.Pick(worldFrame.DirectionalLights),
            Illuminance = Sun.GetGroundIlluminance(worldFrame.DirectionalLights),
            FrameCount = _frameCount,
            MeshUses = ToMemory(_instances.MeshUses, ref _meshUseArray),
            InstancesVersion = _instances.Version,
            MovedVersion = _instances.MovedVersion,
            MovedMin = _instances.MovedMin,
            MovedMax = _instances.MovedMax,
        };

        return true;
    }
}
