using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using RendererComponent = Magic.Ecs.Components.Renderer;

namespace Magic.Graphics;

/// <summary>
/// Core's scene step: it puts the world on the GPU once a frame, as the <see cref="GpuScene"/> that the renderers
/// take.
/// </summary>
/// <remarks>
/// <see cref="Publish"/> hands the world from the game thread through a mailbox. The step runs on the render thread.
/// Core makes it when a gem provides the GPU.
/// </remarks>
internal sealed class SceneStep(
    IGraphicsApi gpu,
    GpuModels models,
    GpuTextures textures,
    GpuMaterials materials,
    GpuFailures failures,
    Assets assets
) : IRenderInto<GpuScene>, IHookIntoDomainLoading
{
    /// <summary>
    /// The frames that a new world draws with all it needs before it counts as settled.
    /// </summary>
    private const int SettleFrames = 30;

    private readonly Mailbox<SceneFrame> _frames = new();

    /// <summary>
    /// The shapes of the models of the convex volumes.
    /// </summary>
    private readonly ConvexHulls _hulls = new(assets);

    private readonly RendererPublisher _publisher = new();

    private readonly Instances _instances = new(assets, models, materials, failures);

    private readonly List<GpuClusteredLight> _lightRows = [];

    private readonly List<SceneLight> _lights = [];

    private readonly List<SceneSortedInstance> _sorted = [];

    private SceneBatch[] _batchArray = [];

    private SceneMeshUse[] _meshUseArray = [];

    private SceneLight[] _lightArray = [];

    private SceneSortedInstance[] _sortedArray = [];

    private ImmutableArray<Handle<Domain>> _domains = [];

    private uint _frameCount;

    private TaskCompletionSource? _settled;

    private int _settledFrames;

    /// <summary>
    /// Hands the world as it is after this frame's hooks to the render thread. Game thread.
    /// </summary>
    public void Publish(World world)
    {
        _frames.Back.Fill(world, _hulls);
        _frames.Publish();
        _publisher.Publish(world);
    }

    public async Task OnDomainLoadingAsync(
        ImmutableArray<ImmutableArray<IComponent>> entities,
        CancellationToken cancel
    )
    {
        // What the entities draw starts to load now, and the loading screen waits until the models are on the GPU.
        HashSet<Handle<Model>> drawn = [];
        foreach (ImmutableArray<IComponent> components in entities)
        {
            foreach (IComponent component in components)
            {
                if (component is RendererComponent renderer && renderer.Model != Handle<Model>.None)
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

    public GpuScene? Render(in RenderFrame frame, RenderGraph graph)
    {
        if (_frames.TakeNewest() is not { } scene)
            return null;

        _frameCount++;
        bool isWorldNew = !scene.Domains.AsSpan().SequenceEqual(_domains.AsSpan());
        _domains = scene.Domains;
        textures.Update(graph);
        if (!models.Update(graph, out string? error) || !materials.Update(graph, out error))
        {
            frame.Fail(RenderFailure.Resource, "The world is not on the GPU", error ?? string.Empty);

            return null;
        }

        CollectLights(scene);
        while (_publisher.Reader.TryRead(out RendererChanges? changes))
        {
            _instances.Apply(changes);
            _publisher.Return(changes);
        }

        _instances.Prepare();
        if (!TryUpload(graph, out GpuScene gpuScene, scene, isWorldNew))
        {
            frame.Fail(RenderFailure.Resource, "The world is not on the GPU", "a scene buffer was not made.");

            return null;
        }

        CheckSettled();

        return gpuScene;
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
    /// A buffer of <paramref name="rows"/>, at the power of two at or above their bytes, so that it seldom grows.
    /// </summary>
    private Result<GpuBuffer> GetRows<T>(string name, List<T> rows)
        where T : struct
    {
        long bytes = (long)Math.Max(rows.Count, 1) * Marshal.SizeOf<T>();

        return gpu.GetBuffer(
            new BufferDescription(name, (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes, 256)))
        );
    }

    private void CheckSettled()
    {
        if (Volatile.Read(ref _settled) is not { } settled)
            return;

        bool isPending = models.PendingCount + textures.PendingCount + materials.PendingCount > 0;
        _settledFrames = isPending ? 0 : _settledFrames + 1;
        if (_settledFrames < SettleFrames)
            return;

        if (Interlocked.CompareExchange(ref _settled, null, settled) == settled)
            settled.TrySetResult();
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

    /// <summary>
    /// Collects the instances that draw on their own from their rows as they are this frame.
    /// </summary>
    private void CollectSorted()
    {
        _sorted.Clear();
        ReadOnlySpan<GpuInstance> rows = CollectionsMarshal.AsSpan(_instances.Rows);
        foreach (int row in _instances.SortedRows)
        {
            ref readonly GpuInstance instance = ref rows[row];
            _sorted.Add(
                new SceneSortedInstance(row, (int)instance.Batch, (int)instance.Mesh, instance.WorldFromLocal.W)
            );
        }
    }

    private bool TryUpload(RenderGraph graph, out GpuScene scene, SceneFrame frame, bool isWorldNew)
    {
        scene = default;
        Result<GpuBuffer> instances = GetRows("Instances", _instances.Rows);
        Result<GpuBuffer> batches = GetRows("Batches", _instances.BatchRows);
        Result<GpuBuffer> groups = GetRows("Draw groups", _instances.GroupMeshes);
        Result<GpuBuffer> lights = GetRows("Lights", _lightRows);
        Result<GpuBuffer> constants = gpu.GetBuffer(new BufferDescription("Scene", Marshal.SizeOf<SceneConstants>()));
        if (!Result.FindFailure(instances, batches, groups, lights, constants).Ok || !failures.Update(graph))
            return false;

        SceneConstants row = new()
        {
            Vertices = models.Vertices.Id,
            Indices = models.Indices.Id,
            Meshes = models.Meshes.Id,
            Instances = instances.Value.Id,
            Materials = materials.Rows.Id,
            InstanceCount = (uint)_instances.Rows.Count,
            FrameCount = _frameCount,
            Failures = failures.Table.Id,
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

        CollectSorted();
        scene = new GpuScene
        {
            Constants = constants.Value,
            Frame = frame,
            Vertices = models.Vertices,
            Indices = models.Indices,
            Meshes = models.Meshes,
            Instances = instances.Value,
            InstanceCount = _instances.Rows.Count,
            MeshList = models.MeshList,
            Materials = materials.Rows,
            Failures = failures.Table,
            Groups = groups.Value,
            BatchRows = batches.Value,
            Batches = ToMemory(_instances.Batches, ref _batchArray),
            SortedInstances = ToMemory(_sorted, ref _sortedArray),
            DrawCount = draws,
            Lights = lights.Value,
            LightList = ToMemory(_lights, ref _lightArray),
            Sun = Lights.PickSun(frame.DirectionalLights),
            WorldIlluminance = Lights.GetWorldIlluminance(frame.DirectionalLights),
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
}
