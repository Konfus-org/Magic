using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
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
/// loaded. A model that nothing asked for in <see cref="GpuResources.AssetUnusedSec"/> seconds unloads: its rows and
/// its ranges of the pools are free for the next model, and a pool ends earlier when its last range is free. Nothing
/// moves a mesh that stays, so the index of a mesh holds while its model is on the GPU. Each load has a version, so
/// what keeps data by the index of a mesh sees when the index holds a different mesh. When a gem gives
/// <see cref="IExtraGeometry"/>, each mesh's extra vertices follow its own in the pool of vertices, and its extra
/// indices follow its own in the pool of indices. Render thread.
/// </remarks>
internal sealed class GpuMeshes(Assets assets, GpuResources gpu, IExtraGeometry? extraGeometry = null)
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

    // The time of the frame that last asked for each model.
    private readonly Dictionary<ulong, double> _askedSec = [];

    private readonly List<ulong> _unused = [];

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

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
    /// The levels of detail that a mesh in the pools draws at (<see cref="WorldMesh.LevelCount"/>).
    /// </summary>
    public int GetLevelCount(uint mesh) => _meshList[(int)mesh].LevelCount;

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
        _askedSec[model.Id] = _nowSec;
        if (_models.TryGetValue(model.Id, out ModelEntry entry))
            return entry;

        entry = new ModelEntry(GpuState.Loading, 0, [], null);
        _models[model.Id] = entry;
        LoadAsync(model).FireAndForget();

        return entry;
    }

    /// <summary>
    /// Unloads each model that nothing asked for since <paramref name="keepSinceSec"/>, asks for the pools, and copies
    /// the meshes that loaded into them, as many as the upload ring holds.
    /// </summary>
    /// <remarks>
    /// When a pool was not made, <paramref name="frame"/> lacks a resource, and then draws nothing. The frame's
    /// <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </remarks>
    public void Update(in RenderFrame frame, double keepSinceSec)
    {
        _nowSec = frame.AppSec;
        UnloadUnused(keepSinceSec);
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
            BufferDescription.CreateGrowing("World vertices", (long)vertices * GpuVertex.Size, minBytes: MinPoolBytes)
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
                (long)meshes * Unsafe.SizeOf<GpuMesh>(),
                minBytes: MinPoolBytes
            )
        );
        if (frame.LacksResource)
            return;

        gpu.ReportUse(Vertices, (long)_vertexRanges.UsedCount * GpuVertex.Size);
        gpu.ReportUse(Indices, (long)_indexRanges.UsedCount * sizeof(uint));
        gpu.ReportUse(Meshes, (long)_rowRanges.UsedCount * Unsafe.SizeOf<GpuMesh>());
        bool isCopied = false;
        while (_waiting.TryPeek(out (ulong Id, LoadedModel Model) next) && Copy(next.Id, next.Model))
        {
            _waiting.Dequeue();
            isCopied = true;
        }

        // One copy of the list for all the models of the frame.
        if (isCopied)
            _meshArray = [.. _meshList];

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
            (ulong)firstMesh * (ulong)Unsafe.SizeOf<GpuMesh>(),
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
            ExtraGeometry extra = model.Extra.IsDefault ? default : model.Extra[i];
            int vertexCount = mesh.Vertices.Length + extra.Vertices.Length;
            int indexCount = mesh.Indices.Length + extra.Indices.Length;
            Span<GpuVertex> vertices = gpu.Upload<GpuVertex>(
                Vertices,
                vertexCount,
                (ulong)vertexOffset * GpuVertex.Size,
                true
            );
            Span<uint> indices = gpu.Upload<uint>(Indices, indexCount, (ulong)indexOffset * sizeof(uint), true);
            if (vertices.Length < vertexCount || indices.Length < indexCount)
            {
                // Rows already staged in this frame are overwritten when the model is copied again.
                Free(ranges);

                return false;
            }

            (Vector3 center, Vector3 halfExtents) = model.Bounds[i];
            ReadOnlySpan<Vertex> own = mesh.Vertices.Span;
            for (int v = 0; v < own.Length; v++)
            {
                vertices[v] = GpuVertex.Pack(in own[v], center, halfExtents);
            }

            ReadOnlySpan<Vertex> added = extra.Vertices.Span;
            for (int v = 0; v < added.Length; v++)
            {
                vertices[own.Length + v] = GpuVertex.Pack(in added[v], center, halfExtents);
            }

            mesh.Indices.Span.CopyTo(indices);
            extra.Indices.Span.CopyTo(indices[mesh.Indices.Length..]);

            rows[i] = new GpuMesh
            {
                FirstIndex = (uint)indexOffset,
                IndexCount = (uint)mesh.Indices.Length,
                VertexOffset = vertexOffset,
                VertexCount = (uint)vertexCount,
                AabbCenter = center,
                AabbHalfExtents = halfExtents,
                BoundingRadius = halfExtents.Length(),
            };
            vertexOffset += vertexCount;
            indexOffset += indexCount;
        }

        uint version = _nextVersion++;
        ResizeRows();

        int[] slots = new int[model.Model.Meshes.Length];
        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            slots[i] = model.Model.Meshes[i].MaterialSlot;
            ExtraGeometry extra = model.Extra.IsDefault ? default : model.Extra[i];
            _meshes[firstMesh + i] = rows[i];
            _meshList[firstMesh + i] = new WorldMesh(
                new Handle<Model>(id),
                i,
                (int)rows[i].FirstIndex,
                (int)rows[i].IndexCount,
                rows[i].VertexOffset,
                version,
                (int)rows[i].VertexCount,
                extra.Vertices.Length,
                extra.Indices.Length,
                1 + extra.Levels
            );
        }

        _ranges[id] = ranges;
        _askedSec[id] = _nowSec;
        _models[id] = new ModelEntry(
            GpuState.Ready,
            firstMesh,
            ImmutableCollectionsMarshal.AsImmutableArray(slots),
            null
        );
        Version++;

        return true;
    }

    /// <summary>
    /// Unloads each model that nothing asked for since <paramref name="keepSinceSec"/>. A model that loads stays until
    /// it has loaded.
    /// </summary>
    private void UnloadUnused(double keepSinceSec)
    {
        _unused.Clear();
        foreach ((ulong id, ModelEntry entry) in _models)
        {
            if (entry.State != GpuState.Loading && _askedSec[id] < keepSinceSec)
                _unused.Add(id);
        }

        foreach (ulong id in _unused)
        {
            _models.Remove(id);
            _askedSec.Remove(id);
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

        ImmutableArray<ExtraGeometry> extra = await LoadExtraGeometryAsync(model, loaded.Value).ConfigureAwait(false);

        // The bounds of each mesh, as Bevy's Aabb: its centre and its half extents. They hold the extra vertices too,
        // as what the gem draws with them is the mesh.
        ImmutableArray<(Vector3, Vector3)> bounds =
        [
            .. loaded.Value.Meshes.Select(
                (mesh, i) =>
                {
                    Vector3 min = new(float.MaxValue);
                    Vector3 max = new(float.MinValue);
                    foreach (Vertex vertex in mesh.Vertices.Span)
                    {
                        min = Vector3.Min(min, vertex.Position);
                        max = Vector3.Max(max, vertex.Position);
                    }

                    foreach (Vertex vertex in extra.IsDefault ? [] : extra[i].Vertices.Span)
                    {
                        min = Vector3.Min(min, vertex.Position);
                        max = Vector3.Max(max, vertex.Position);
                    }

                    return mesh.Vertices.IsEmpty
                        ? (Vector3.Zero, Vector3.Zero)
                        : ((min + max) * 0.5f, (max - min) * 0.5f);
                }
            ),
        ];
        int vertices =
            loaded.Value.Meshes.Sum(static mesh => mesh.Vertices.Length)
            + (extra.IsDefault ? 0 : extra.Sum(static mesh => mesh.Vertices.Length));
        int indices =
            loaded.Value.Meshes.Sum(static mesh => mesh.Indices.Length)
            + (extra.IsDefault ? 0 : extra.Sum(static mesh => mesh.Indices.Length));
        LoadedModel made = new(loaded.Value, extra, bounds, vertices, indices);
        _loaded.Enqueue((model.Id, Result.Success(made)));
    }

    /// <summary>
    /// The extra geometry of each mesh of <paramref name="model"/> that a gem gives, or default when no gem gives it or
    /// it failed; the model then goes on the GPU with its own geometry alone.
    /// </summary>
    private async Task<ImmutableArray<ExtraGeometry>> LoadExtraGeometryAsync(Handle<Model> model, Model loaded)
    {
        if (extraGeometry is null)
            return default;

        Result<ImmutableArray<ExtraGeometry>> extra = await extraGeometry
            .LoadExtraGeometryAsync(model, loaded, CancellationToken.None)
            .ConfigureAwait(false);
        // Each level of detail is a draw of each draw group of the mesh, and a group has at most MaxLevels draws.
        if (
            extra.Ok
            && extra.Value.Length == loaded.Meshes.Length
            && extra.Value.All(static mesh => mesh.Levels is >= 0 and < GpuWorld.MaxLevels)
        )
            return extra.Value;

        string why =
            !extra.Ok ? extra.Error
            : extra.Value.Length != loaded.Meshes.Length
                ? $"it is for {extra.Value.Length} meshes, not its {loaded.Meshes.Length}."
            : $"a mesh has more than {GpuWorld.MaxLevels - 1} levels of detail after its own.";
        Log.Error($"The extra geometry of {assets.GetPath(model) ?? $"model {model.Id}"} did not load: {why}");

        return default;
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

    // Extra holds the extra geometry of each mesh, by its index, or default for none at all.
    private sealed record LoadedModel(
        Model Model,
        ImmutableArray<ExtraGeometry> Extra,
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
