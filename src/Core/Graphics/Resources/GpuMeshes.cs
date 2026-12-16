using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Resources;

/// <summary>
/// The meshes on the GPU: the vertices and the indices of each model's meshes in one pool each, and a row for each
/// mesh.
/// </summary>
/// <remarks>
/// A model loads on a worker at the first ask, and its meshes go into the pools on the render thread when it has
/// loaded. A model that nothing asked for in <see cref="GpuResources.AssetUnusedFrames"/> frames unloads: its rows and
/// its ranges of the pools are free for the next model, and a pool ends earlier when its last range is free. Nothing
/// moves a mesh that stays, so the index of a mesh holds while its model is on the GPU. Each load has a version, so
/// what keeps data by the index of a mesh sees when the index holds a different mesh. Render thread.
/// </remarks>
internal sealed class GpuMeshes(Assets assets, GpuResources gpu)
{
    private const int MinPoolBytes = 1 << 20;

    private readonly Dictionary<ulong, ModelEntry> _models = [];

    private readonly ConcurrentQueue<(ulong Id, Result<LoadedModel> Loaded)> _loaded = new();

    /// <summary>
    /// The meshes that loaded and wait to be copied into the pools, in the order that they loaded.
    /// </summary>
    private readonly Queue<(ulong Id, LoadedModel Model)> _waiting = new();

    private readonly List<GpuMesh> _meshes = [];

    private readonly List<WorldMesh> _meshList = [];

    private WorldMesh[] _meshArray = [];

    // The rows of the meshes and the ranges of the two pools that are in use.
    private readonly RangeAllocator _rowRanges = new();

    private readonly RangeAllocator _vertexRanges = new();

    private readonly RangeAllocator _indexRanges = new();

    // What each model on the GPU has of the rows and the pools.
    private readonly Dictionary<ulong, ModelRanges> _ranges = [];

    // The frame that last asked for each model.
    private readonly Dictionary<ulong, uint> _asked = [];

    private readonly List<ulong> _unused = [];

    // Counts the calls of Update, which are the frames that could ask.
    private uint _frame;

    private uint _nextVersion = 1;

    /// <summary>
    /// The meshes' rows.
    /// </summary>
    public GpuBuffer Meshes { get; private set; }

    public GpuBuffer Vertices { get; private set; }

    public GpuBuffer Indices { get; private set; }

    /// <summary>
    /// Counts the models that came onto the GPU, failed or left it, so a change of what draws is seen.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// How many models load or wait to be copied.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// Each mesh in the pools, by its index. An index that holds no mesh has the version 0.
    /// </summary>
    public ReadOnlyMemory<WorldMesh> MeshList => _meshArray;

    /// <summary>
    /// The box of a mesh in the pools, in the mesh's own space.
    /// </summary>
    public (Vector3 Center, Vector3 HalfExtents) GetBounds(uint mesh) =>
        (_meshes[(int)mesh].AabbCenter, _meshes[(int)mesh].AabbHalfExtents);

    /// <summary>
    /// The model on the GPU, or whether it loads or failed; the first ask starts to load it.
    /// </summary>
    /// <remarks>
    /// Ask in each frame that draws the model, so that it stays on the GPU.
    /// </remarks>
    public ModelEntry Get(Handle<Model> model)
    {
        _asked[model.Id] = _frame;
        if (_models.TryGetValue(model.Id, out ModelEntry entry))
            return entry;

        entry = new ModelEntry(GpuState.Loading, 0, [], null);
        _models[model.Id] = entry;
        LoadAsync(model).FireAndForget();

        return entry;
    }

    /// <summary>
    /// Unloads each model that nothing asked for in <paramref name="unusedFrames"/> frames, asks for the pools, and
    /// copies the meshes that loaded into them, as many as the upload ring holds.
    /// </summary>
    /// <remarks>
    /// When a pool was not made, <paramref name="frame"/> lacks a resource, and then draws nothing.
    /// </remarks>
    public void Update(in RenderFrame frame, uint unusedFrames)
    {
        _frame++;
        UnloadUnused(unusedFrames);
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
        int vertices = _vertexRanges.End;
        int indices = _indexRanges.End;
        int meshes = _rowRanges.End;
        foreach ((ulong _, LoadedModel model) in _waiting)
        {
            vertices += model.VertexCount;
            indices += model.IndexCount;
            meshes += model.Model.Meshes.Length;
        }

        Vertices = gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("World vertices", (long)vertices * Vertex.Size, minBytes: MinPoolBytes)
        );
        Indices = gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "World indices",
                (long)indices * sizeof(uint),
                BufferUsages.Storage | BufferUsages.Index,
                MinPoolBytes
            )
        );
        Meshes = gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "World meshes",
                (long)meshes * Marshal.SizeOf<GpuMesh>(),
                minBytes: MinPoolBytes
            )
        );
        if (frame.LacksResource)
            return;

        gpu.ReportUse(Vertices, (long)_vertexRanges.UsedCount * Vertex.Size);
        gpu.ReportUse(Indices, (long)_indexRanges.UsedCount * sizeof(uint));
        gpu.ReportUse(Meshes, (long)_rowRanges.UsedCount * Marshal.SizeOf<GpuMesh>());
        while (_waiting.TryPeek(out (ulong Id, LoadedModel Model) next) && Copy(next.Id, next.Model))
        {
            _waiting.Dequeue();
        }

        // A model that waits to be copied still has the state of one that loads.
        int pending = 0;
        foreach (ModelEntry entry in _models.Values)
        {
            if (entry.State == GpuState.Loading)
                pending++;
        }

        PendingCount = pending;
    }

    /// <summary>
    /// Copies the meshes of <paramref name="model"/> into the pools, and marks it ready.
    /// </summary>
    /// <returns>False when the upload ring has no room; it is tried again next frame.</returns>
    private bool Copy(ulong id, LoadedModel model)
    {
        ModelRanges ranges = new(
            _rowRanges.Allocate(model.Model.Meshes.Length),
            model.Model.Meshes.Length,
            _vertexRanges.Allocate(model.VertexCount),
            model.VertexCount,
            _indexRanges.Allocate(model.IndexCount),
            model.IndexCount
        );
        int firstMesh = ranges.FirstMesh;
        int vertexOffset = ranges.FirstVertex;
        int indexOffset = ranges.FirstIndex;
        // A model that the ring has no room for fails alone: it waits, and the rest of the world is drawn.
        Span<GpuMesh> rows = gpu.Upload<GpuMesh>(
            Meshes,
            model.Model.Meshes.Length,
            (ulong)firstMesh * (ulong)Marshal.SizeOf<GpuMesh>(),
            true
        );
        if (rows.Length < model.Model.Meshes.Length)
        {
            Free(ranges);

            return false;
        }

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            Mesh mesh = model.Model.Meshes[i];
            Span<Vertex> vertices = gpu.Upload<Vertex>(
                Vertices,
                mesh.Vertices.Length,
                (ulong)vertexOffset * Vertex.Size,
                true
            );
            Span<uint> indices = gpu.Upload<uint>(
                Indices,
                mesh.Indices.Length,
                (ulong)indexOffset * sizeof(uint),
                true
            );
            if (vertices.Length < mesh.Vertices.Length || indices.Length < mesh.Indices.Length)
            {
                // Rows already staged in this frame are overwritten when the model is copied again.
                Free(ranges);

                return false;
            }

            mesh.Vertices.Span.CopyTo(vertices);
            mesh.Indices.Span.CopyTo(indices);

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

        uint version = _nextVersion++;
        ResizeRows();

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            _meshes[firstMesh + i] = rows[i];
            _meshList[firstMesh + i] = new WorldMesh(
                new Handle<Model>(id),
                i,
                (int)rows[i].FirstIndex,
                (int)rows[i].IndexCount,
                rows[i].VertexOffset,
                version
            );
        }

        _meshArray = [.. _meshList];
        _ranges[id] = ranges;
        _asked[id] = _frame;
        ImmutableArray<int> slots = [.. model.Model.Meshes.Select(static mesh => mesh.MaterialSlot)];
        _models[id] = new ModelEntry(GpuState.Ready, firstMesh, slots, null);
        Version++;

        return true;
    }

    /// <summary>
    /// Unloads each model that nothing asked for in <paramref name="unusedFrames"/> frames. A model that loads stays
    /// until it has loaded.
    /// </summary>
    private void UnloadUnused(uint unusedFrames)
    {
        _unused.Clear();
        foreach ((ulong id, ModelEntry entry) in _models)
        {
            if (entry.State != GpuState.Loading && _frame - _asked[id] > unusedFrames)
                _unused.Add(id);
        }

        foreach (ulong id in _unused)
        {
            _models.Remove(id);
            _asked.Remove(id);
            Version++;

            // A model that failed has no ranges.
            if (!_ranges.Remove(id, out ModelRanges ranges))
                continue;

            CollectionsMarshal.AsSpan(_meshes).Slice(ranges.FirstMesh, ranges.MeshCount).Clear();
            CollectionsMarshal.AsSpan(_meshList).Slice(ranges.FirstMesh, ranges.MeshCount).Clear();
            Free(ranges);
        }

        if (_unused.Count == 0)
            return;

        ResizeRows();
        _meshArray = [.. _meshList];
    }

    private void Free(in ModelRanges ranges)
    {
        _rowRanges.Free(ranges.FirstMesh, ranges.MeshCount);
        _vertexRanges.Free(ranges.FirstVertex, ranges.VertexCount);
        _indexRanges.Free(ranges.FirstIndex, ranges.IndexCount);
    }

    /// <summary>
    /// Makes the lists of the meshes as long as the rows that are in use reach, with no mesh in a new row.
    /// </summary>
    private void ResizeRows()
    {
        int count = _meshes.Count;
        CollectionsMarshal.SetCount(_meshes, _rowRanges.End);
        CollectionsMarshal.SetCount(_meshList, _rowRanges.End);
        if (_rowRanges.End <= count)
            return;

        // A list that grows gives out what was in its array before.
        CollectionsMarshal.AsSpan(_meshes)[count..].Clear();
        CollectionsMarshal.AsSpan(_meshList)[count..].Clear();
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

    /// <summary>
    /// What a model has on the GPU: its rows of the meshes, and its ranges of the vertices and the indices.
    /// </summary>
    private readonly record struct ModelRanges(
        int FirstMesh,
        int MeshCount,
        int FirstVertex,
        int VertexCount,
        int FirstIndex,
        int IndexCount
    );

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
