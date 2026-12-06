using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// The models on the GPU: every mesh's vertices and indices in one pool each, and a row for each mesh.
/// </summary>
/// <remarks>
/// A model loads on a worker at the first ask, and its meshes go into the pools on the render thread when it has
/// loaded. The pools only grow. Render thread.
/// </remarks>
internal sealed class Models(AssetManager assets, IGraphicsApi gpu)
{
    private const int MinPoolBytes = 1 << 20;

    private readonly Dictionary<ulong, ModelEntry> _models = [];

    private readonly ConcurrentQueue<(ulong Id, Result<LoadedModel> Loaded)> _loaded = new();

    /// <summary>
    /// The meshes that loaded and wait to be copied into the pools, in the order that they loaded.
    /// </summary>
    private readonly Queue<(ulong Id, LoadedModel Model)> _waiting = new();

    private readonly List<GpuMesh> _meshes = [];

    private readonly List<SceneMesh> _meshList = [];

    private SceneMesh[] _meshArray = [];

    private int _vertexCount;

    private int _indexCount;

    /// <summary>
    /// The meshes' rows, as many as <see cref="MeshCount"/>.
    /// </summary>
    public GpuBuffer Meshes { get; private set; }

    public GpuBuffer Vertices { get; private set; }

    public GpuBuffer Indices { get; private set; }

    public int MeshCount => _meshes.Count;

    /// <summary>
    /// Counts the models that came onto the GPU or failed, so a change of what draws is seen.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// How many models load or wait to be copied.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// Each mesh in the pools, by its index.
    /// </summary>
    public ReadOnlyMemory<SceneMesh> MeshList => _meshArray;

    /// <summary>
    /// The box of a mesh in the pools, in the mesh's own space.
    /// </summary>
    public (Vector3 Center, Vector3 HalfExtents) GetBounds(uint mesh) =>
        (_meshes[(int)mesh].AabbCenter, _meshes[(int)mesh].AabbHalfExtents);

    /// <summary>
    /// The model on the GPU, or whether it loads or failed; the first ask starts to load it.
    /// </summary>
    public ModelEntry Get(Handle<Model> model)
    {
        if (_models.TryGetValue(model.Id, out ModelEntry entry))
            return entry;

        entry = new ModelEntry(GpuState.Loading, 0, [], null);
        _models[model.Id] = entry;
        LoadAsync(model).FireAndForget();

        return entry;
    }

    /// <summary>
    /// Asks for the pools, and copies the meshes that loaded into them, as many as the upload ring holds.
    /// </summary>
    /// <returns>False when a pool could not be made; the frame then draws nothing.</returns>
    public bool Update(RenderGraph graph, out string? error)
    {
        while (_loaded.TryDequeue(out (ulong Id, Result<LoadedModel> Loaded) done))
        {
            if (done.Loaded.Ok)
            {
                _waiting.Enqueue((done.Id, done.Loaded.Value));
                continue;
            }

            _models[done.Id] = new ModelEntry(GpuState.Failed, 0, [], done.Loaded.Error);
            Version++;
        }

        // The pools grow to hold what waits, so a growth copies the old contents once.
        int vertices = _vertexCount;
        int indices = _indexCount;
        int meshes = _meshes.Count;
        foreach ((ulong _, LoadedModel model) in _waiting)
        {
            vertices += model.VertexCount;
            indices += model.IndexCount;
            meshes += model.Model.Meshes.Length;
        }

        Result<GpuBuffer> vertexPool = gpu.GetBuffer(Describe("Scene vertices", (long)vertices * Vertex.Size, 0));
        Result<GpuBuffer> indexPool = gpu.GetBuffer(
            Describe("Scene indices", (long)indices * sizeof(uint), BufferUsages.Index)
        );
        Result<GpuBuffer> meshRows = gpu.GetBuffer(
            Describe("Scene meshes", (long)meshes * Marshal.SizeOf<GpuMesh>(), 0)
        );
        Result found = Result.FindFailure(vertexPool, indexPool, meshRows);
        if (!found.Ok)
        {
            error = found.Error;

            return false;
        }

        Vertices = vertexPool.Value;
        Indices = indexPool.Value;
        Meshes = meshRows.Value;
        while (_waiting.TryPeek(out (ulong Id, LoadedModel Model) next) && Copy(graph, next.Id, next.Model))
        {
            _waiting.Dequeue();
        }

        PendingCount = _waiting.Count + CountLoading();
        error = null;

        return true;
    }

    /// <summary>
    /// A buffer of the power of two that holds <paramref name="bytes"/>, so that it seldom grows.
    /// </summary>
    private static BufferDescription Describe(string name, long bytes, BufferUsages extra) =>
        new(
            name,
            (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes, MinPoolBytes)),
            BufferUsages.Storage | extra
        );

    private int CountLoading()
    {
        int loading = 0;
        foreach (ModelEntry entry in _models.Values)
        {
            if (entry.State == GpuState.Loading)
                loading++;
        }

        return loading - _waiting.Count;
    }

    /// <summary>
    /// Copies the meshes of <paramref name="model"/> into the pools, and marks it ready.
    /// </summary>
    /// <returns>False when the upload ring has no room; it is tried again next frame.</returns>
    private bool Copy(RenderGraph graph, ulong id, LoadedModel model)
    {
        int firstMesh = _meshes.Count;
        int vertexOffset = _vertexCount;
        int indexOffset = _indexCount;
        Span<GpuMesh> rows = graph.Upload<GpuMesh>(
            Meshes,
            model.Model.Meshes.Length,
            (ulong)firstMesh * (ulong)Marshal.SizeOf<GpuMesh>()
        );
        if (rows.Length < model.Model.Meshes.Length)
            return false;

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            Mesh mesh = model.Model.Meshes[i];
            bool isSent =
                graph.Upload(Vertices, mesh.Vertices.Span, (ulong)vertexOffset * Vertex.Size)
                && graph.Upload(Indices, mesh.Indices.Span, (ulong)indexOffset * sizeof(uint));
            if (!isSent)
            {
                // Rows already staged in this frame are overwritten when the model is copied again.
                return false;
            }

            (Vector3 center, Vector3 halfExtents) = model.Bounds[i];
            rows[i] = new GpuMesh
            {
                FirstIndex = (uint)indexOffset,
                IndexCount = (uint)mesh.Indices.Length,
                VertexOffset = vertexOffset,
                VertexCount = (uint)mesh.Vertices.Length,
                AabbCenter = center,
                AabbHalfExtents = halfExtents,
                BoundingRadius = halfExtents.Length(),
            };
            vertexOffset += mesh.Vertices.Length;
            indexOffset += mesh.Indices.Length;
        }

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            _meshes.Add(rows[i]);
            _meshList.Add(
                new SceneMesh(
                    new Handle<Model>(id),
                    i,
                    (int)rows[i].FirstIndex,
                    (int)rows[i].IndexCount,
                    rows[i].VertexOffset
                )
            );
        }

        _meshArray = [.. _meshList];

        _vertexCount = vertexOffset;
        _indexCount = indexOffset;
        ImmutableArray<int> slots = [.. model.Model.Meshes.Select(static mesh => mesh.MaterialSlot)];
        _models[id] = new ModelEntry(GpuState.Ready, firstMesh, slots, null);
        Version++;

        return true;
    }

    private async Task LoadAsync(Handle<Model> model)
    {
        Result<Model> loaded = await assets.LoadAsync(model, null, CancellationToken.None).ConfigureAwait(false);
        if (!loaded.Ok)
        {
            _loaded.Enqueue((model.Id, Result.Failure(loaded.Error)));

            return;
        }

        // The bounds of each mesh, as Bevy's Aabb: its centre and its half extents.
        ImmutableArray<(Vector3, Vector3)> bounds =
        [
            .. loaded.Value.Meshes.Select(static mesh =>
            {
                Vector3 min = new(float.MaxValue);
                Vector3 max = new(float.MinValue);
                foreach (Vertex vertex in mesh.Vertices.Span)
                {
                    min = Vector3.Min(min, vertex.Position);
                    max = Vector3.Max(max, vertex.Position);
                }

                return mesh.Vertices.IsEmpty ? (Vector3.Zero, Vector3.Zero) : ((min + max) * 0.5f, (max - min) * 0.5f);
            }),
        ];
        int vertices = loaded.Value.Meshes.Sum(static mesh => mesh.Vertices.Length);
        int indices = loaded.Value.Meshes.Sum(static mesh => mesh.Indices.Length);
        _loaded.Enqueue((model.Id, Result.Success(new LoadedModel(loaded.Value, bounds, vertices, indices))));
    }

    private sealed record LoadedModel(
        Model Model,
        ImmutableArray<(Vector3 Center, Vector3 HalfExtents)> Bounds,
        int VertexCount,
        int IndexCount
    );
}

/// <summary>
/// A model on the GPU: whether it is ready, the row of its first mesh, and the material slot of each mesh.
/// </summary>
internal readonly record struct ModelEntry(
    GpuState State,
    int FirstMesh,
    ImmutableArray<int> MaterialSlots,
    string? Error
);
