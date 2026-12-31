using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The upload of the models: the vertices and the indices of each model's meshes in one pool each, and a row for each
/// mesh, through a <see cref="GpuResourceCache{TSource, T}"/>.
/// </summary>
/// <remarks>
/// A model loads on a worker at the first ask, and its meshes go into the pools on the render thread when it has
/// loaded. A model that nothing asked for in <see cref="GpuResources.AssetUnusedSec"/> seconds unloads: its rows and
/// its ranges of the pools are free for the next model, and a pool ends earlier when its last range is free. Nothing
/// moves a mesh that stays, so the index of a mesh holds while its model is on the GPU. A model that loads again
/// gets new rows and ranges, and the ones before are free when it is there. Each load has a version, so what keeps
/// data by the index of a mesh sees when the index holds a different mesh, or one that looks different
/// (<see cref="Renew"/>). When a gem gives <see cref="IExtraGeometry"/>, each mesh's extra vertices follow its own in
/// the pool of vertices, and its extra indices follow its own in the pool of indices. Render thread.
/// </remarks>
internal sealed class GpuMeshes : IGpuUpload<GpuMeshes.LoadedModel, GpuModel>
{
    private const int MinPoolBytes = 1 << 20;

    private readonly Assets _assets;

    private readonly GpuResources _gpu;

    private readonly RenderGraph _graph;

    private readonly IExtraGeometry? _extraGeometry;

    private readonly Log _log;

    private readonly GpuResourceCache<LoadedModel, GpuModel> _models;

    private readonly List<GpuMesh> _meshes = [];

    private readonly List<WorldMesh> _meshList = [];

    private WorldMesh[] _meshArray = [];

    // The rows of the meshes and the ranges of the two pools that are in use.
    private readonly RangeAllocator _rowRanges = new();

    private readonly RangeAllocator _vertexRanges = new();

    private readonly RangeAllocator _indexRanges = new();

    // The rows, vertices and indices that the pools of this frame hold.
    private ModelCounts _capacity;

    // What the models that the pools had no room for need, so that the pools of the next frame hold them.
    private ModelCounts _needed;

    // Whether a model came into the pools or left them since the list of the meshes was made.
    private bool _isMeshListChanged;

    private uint _nextVersion = 1;

    // Counts the calls of Renew.
    private int _renewedCount;

    public GpuMeshes(Assets assets, GpuResources gpu, RenderGraph graph, IExtraGeometry? extraGeometry, Log log)
    {
        _assets = assets;
        _gpu = gpu;
        _graph = graph;
        _extraGeometry = extraGeometry;
        _log = log;
        _models = new GpuResourceCache<LoadedModel, GpuModel>(this, log);
    }

    /// <summary>
    /// The meshes' rows.
    /// </summary>
    public GpuBuffer Meshes { get; private set; }

    public GpuBuffer Vertices { get; private set; }

    public GpuBuffer Indices { get; private set; }

    /// <summary>
    /// Counts the models that came onto the GPU, failed, left it or were renewed, so a change of what draws is seen.
    /// </summary>
    public int Version => _models.Version + _renewedCount;

    /// <summary>
    /// How many models load or wait to be copied.
    /// </summary>
    public int PendingCount => _models.PendingCount;

    /// <summary>
    /// Each mesh in the pools, by its index.
    /// </summary>
    /// <remarks>
    /// An index that holds no mesh has the version 0.
    /// </remarks>
    public ReadOnlyMemory<WorldMesh> MeshList
    {
        get
        {
            // One copy of the list for all the models that came or left since the last.
            if (_isMeshListChanged)
                _meshArray = [.. _meshList];

            _isMeshListChanged = false;

            return _meshArray;
        }
    }

    /// <summary>
    /// Loads again what is here from the asset with <paramref name="id"/>, as its file changed.
    /// </summary>
    public void Reload(ulong id) => _models.Reload(id);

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
    public GpuResource<GpuModel> Get(AssetHandle<Model> model) => _models.Get(model.Id);

    /// <summary>
    /// Why <paramref name="model"/> did not load, or null when it did not fail to load.
    /// </summary>
    public string? GetError(AssetHandle<Model> model) => _models.GetError(model.Id);

    /// <summary>
    /// Gives the meshes of <paramref name="model"/> a new version, as if the model loaded again, because the look of a
    /// material that draws them changed.
    /// </summary>
    /// <remarks>
    /// All the meshes get one version, as in a load: what a gem keeps for a whole model holds the version of its first
    /// mesh.
    /// </remarks>
    public void Renew(in GpuModel model)
    {
        uint version = _nextVersion++;
        foreach (
            ref WorldMesh mesh in CollectionsMarshal
                .AsSpan(_meshList)
                .Slice(model.FirstMesh, model.MaterialSlots.Length)
        )
        {
            mesh = mesh with { Version = version };
        }

        _renewedCount++;
        _isMeshListChanged = true;
    }

    /// <summary>
    /// Asks for the pools, unloads each model that nothing asked for since <paramref name="keepSinceSec"/>, and copies
    /// the meshes that loaded into the pools, as many as the staging ring holds.
    /// </summary>
    /// <remarks>
    /// When a pool was not made, <paramref name="frame"/> lacks a resource, and then draws nothing. The frame's
    /// <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </remarks>
    public void Update(in RenderFrame frame, double keepSinceSec)
    {
        // The pools grow to hold all that had no room in the frame before, so a growth copies the old contents once.
        BufferDescription vertices = BufferDescription.CreateGrowing(
            CoreResources.WorldVertices,
            (long)(_vertexRanges.End + _needed.Vertices) * GpuVertex.Bytes,
            minBytes: MinPoolBytes
        );
        BufferDescription indices = BufferDescription.CreateGrowing(
            CoreResources.WorldIndices,
            (long)(_indexRanges.End + _needed.Indices) * sizeof(uint),
            BufferUsages.Storage | BufferUsages.Index,
            MinPoolBytes
        );
        BufferDescription meshes = BufferDescription.CreateGrowing(
            CoreResources.WorldMeshes,
            (long)(_rowRanges.End + _needed.Meshes) * Unsafe.SizeOf<GpuMesh>(),
            minBytes: MinPoolBytes
        );
        Vertices = _graph.GetBuffer(frame, vertices);
        Indices = _graph.GetBuffer(frame, indices);
        Meshes = _graph.GetBuffer(frame, meshes);
        if (frame.LacksResource)
            return;

        _capacity = new ModelCounts(
            (int)(meshes.Bytes / Unsafe.SizeOf<GpuMesh>()),
            (int)(vertices.Bytes / GpuVertex.Bytes),
            (int)(indices.Bytes / sizeof(uint))
        );
        _needed = default;

        _gpu.ReportUse(Vertices, (long)_vertexRanges.UsedCount * GpuVertex.Bytes);
        _gpu.ReportUse(Indices, (long)_indexRanges.UsedCount * sizeof(uint));
        _gpu.ReportUse(Meshes, (long)_rowRanges.UsedCount * Unsafe.SizeOf<GpuMesh>());
        _models.Update(frame, keepSinceSec);
    }

    public async Task<Result<LoadedModel>> LoadAsync(ulong id, CancellationToken cancel)
    {
        AssetHandle<Model> model = new(id);
        Result<Model> loaded = await _assets.LoadAsync(model, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        ImmutableArray<ExtraGeometry> extra = await LoadExtraGeometryAsync(model, loaded.Value, cancel)
            .ConfigureAwait(false);

        // The bounds of each mesh, as Bevy's Aabb: its center and its half extents. They hold the extra vertices too,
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

        return Result.Success(new LoadedModel(loaded.Value, extra, bounds, vertices, indices));
    }

    /// <summary>
    /// Copies the meshes of <paramref name="source"/> into the pools.
    /// </summary>
    /// <returns>
    /// <see cref="GpuState.Loading"/> when the pools or the staging ring have no room; it is tried again next frame.
    /// </returns>
    public GpuResource<GpuModel> Upload(in RenderFrame frame, ulong id, LoadedModel source)
    {
        LoadedModel model = source;
        int[] slots = new int[model.Model.Meshes.Length];
        GpuModel ranges = new(
            _rowRanges.Allocate(slots.Length),
            _vertexRanges.Allocate(model.VertexCount),
            model.VertexCount,
            _indexRanges.Allocate(model.IndexCount),
            model.IndexCount,
            ImmutableCollectionsMarshal.AsImmutableArray(slots)
        );
        int firstMesh = ranges.FirstMesh;
        int vertexOffset = ranges.FirstVertex;
        int indexOffset = ranges.FirstIndex;
        // A model that loaded after the pools of this frame were sized can end past them: the next frame's hold it.
        if (
            _rowRanges.End > _capacity.Meshes
            || _vertexRanges.End > _capacity.Vertices
            || _indexRanges.End > _capacity.Indices
        )
        {
            FreeRanges(ranges);
            _needed = new ModelCounts(
                _needed.Meshes + slots.Length,
                _needed.Vertices + model.VertexCount,
                _needed.Indices + model.IndexCount
            );

            return new GpuResource<GpuModel>(GpuState.Loading, default);
        }

        // A model that the ring has no room for fails alone: it waits, and the rest of the world is drawn.
        Span<GpuMesh> rows = _gpu.Upload<GpuMesh>(
            frame,
            Meshes,
            model.Model.Meshes.Length,
            (ulong)firstMesh * (ulong)Unsafe.SizeOf<GpuMesh>(),
            true
        );
        if (rows.Length < model.Model.Meshes.Length)
        {
            FreeRanges(ranges);

            return new GpuResource<GpuModel>(GpuState.Loading, default);
        }

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            Mesh mesh = model.Model.Meshes[i];
            ExtraGeometry extra = model.Extra.IsDefault ? default : model.Extra[i];
            int vertexCount = mesh.Vertices.Length + extra.Vertices.Length;
            int indexCount = mesh.Indices.Length + extra.Indices.Length;
            Span<GpuVertex> vertices = _gpu.Upload<GpuVertex>(
                frame,
                Vertices,
                vertexCount,
                (ulong)vertexOffset * GpuVertex.Bytes,
                true
            );
            Span<uint> indices = _gpu.Upload<uint>(frame, Indices, indexCount, (ulong)indexOffset * sizeof(uint), true);
            if (vertices.Length < vertexCount || indices.Length < indexCount)
            {
                // Rows already staged in this frame are overwritten when the model is copied again.
                FreeRanges(ranges);

                return new GpuResource<GpuModel>(GpuState.Loading, default);
            }

            (Vector3 center, Vector3 halfExtents) = model.Bounds[i];
            PositionGrid grid = PositionGrid.Fit(center, halfExtents);
            ReadOnlySpan<Vertex> own = mesh.Vertices.Span;
            for (int v = 0; v < own.Length; v++)
            {
                vertices[v] = GpuVertex.Pack(in own[v], grid);
            }

            ReadOnlySpan<Vertex> added = extra.Vertices.Span;
            for (int v = 0; v < added.Length; v++)
            {
                vertices[own.Length + v] = GpuVertex.Pack(in added[v], grid);
            }

            mesh.Indices.Span.CopyTo(indices);
            extra.Indices.Span.CopyTo(indices[mesh.Indices.Length..]);

            rows[i] = new GpuMesh
            {
                FirstIndex = (uint)indexOffset,
                IndexCount = (uint)mesh.Indices.Length,
                VertexOffset = vertexOffset,
                VertexCount = (uint)vertexCount,
                AabbCenter = grid.Center,
                AabbHalfExtents = grid.HalfExtents,
                BoundingRadius = grid.HalfExtents.Length(),
                PositionSteps = grid.Exponents,
            };
            vertexOffset += vertexCount;
            indexOffset += indexCount;
        }

        uint version = _nextVersion++;
        ResizeRows();

        for (int i = 0; i < model.Model.Meshes.Length; i++)
        {
            slots[i] = model.Model.Meshes[i].MaterialSlot;
            ExtraGeometry extra = model.Extra.IsDefault ? default : model.Extra[i];
            _meshes[firstMesh + i] = rows[i];
            _meshList[firstMesh + i] = new WorldMesh(
                new AssetHandle<Model>(id),
                i,
                (int)rows[i].FirstIndex,
                (int)rows[i].IndexCount,
                rows[i].VertexOffset,
                version,
                (int)rows[i].VertexCount,
                extra.Vertices.Length,
                extra.Indices.Length,
                1 + extra.LevelCount
            );
        }

        _isMeshListChanged = true;

        return new GpuResource<GpuModel>(GpuState.Ready, ranges);
    }

    /// <summary>
    /// Frees the rows and the ranges of the pools of <paramref name="value"/> for the next model.
    /// </summary>
    public void Destroy(ulong id, GpuModel value)
    {
        CollectionsMarshal.AsSpan(_meshes).Slice(value.FirstMesh, value.MaterialSlots.Length).Clear();
        CollectionsMarshal.AsSpan(_meshList).Slice(value.FirstMesh, value.MaterialSlots.Length).Clear();
        FreeRanges(value);
        ResizeRows();
        _isMeshListChanged = true;
    }

    private void FreeRanges(in GpuModel ranges)
    {
        _rowRanges.Free(ranges.FirstMesh, ranges.MaterialSlots.Length);
        _vertexRanges.Free(ranges.FirstVertex, ranges.VertexCount);
        _indexRanges.Free(ranges.FirstIndex, ranges.IndexCount);
    }

    // Makes the lists of the meshes as long as the rows that are in use reach, with no mesh in a new row.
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

    // The extra geometry of each mesh of model that a gem gives, or default when no gem gives it or
    // it failed; the model then goes on the GPU with its own geometry alone.
    private async Task<ImmutableArray<ExtraGeometry>> LoadExtraGeometryAsync(
        AssetHandle<Model> model,
        Model loaded,
        CancellationToken cancel
    )
    {
        if (_extraGeometry is null)
            return default;

        Result<ImmutableArray<ExtraGeometry>> extra = await _extraGeometry
            .LoadExtraGeometryAsync(model, loaded, cancel)
            .ConfigureAwait(false);
        // Each level of detail is a draw of each draw group of the mesh, and a group has at most MaxLevels draws.
        if (
            extra.Ok
            && extra.Value.Length == loaded.Meshes.Length
            && extra.Value.All(static mesh => mesh.LevelCount is >= 0 and < GpuWorld.MaxLevels)
        )
        {
            return extra.Value;
        }

        string reason = extra switch
        {
            _ when !extra.Ok => extra.Error,
            _ when extra.Value.Length != loaded.Meshes.Length =>
                $"it is for {extra.Value.Length} meshes, not its {loaded.Meshes.Length}.",
            _ => $"a mesh has more than {GpuWorld.MaxLevels - 1} levels of detail after its own.",
        };
        _log.Error($"The extra geometry of {_assets.GetPath(model) ?? $"model {model.Id}"} did not load: {reason}");

        return default;
    }

    // A count of rows of the meshes, of vertices and of indices.
    private readonly record struct ModelCounts(int Meshes, int Vertices, int Indices);

    /// <summary>
    /// A model that loaded, with what its upload needs: the extra geometry of each mesh, by its index, or default for
    /// none at all; the bounds of each mesh; and its counts of vertices and indices.
    /// </summary>
    internal sealed record LoadedModel(
        Model Model,
        ImmutableArray<ExtraGeometry> Extra,
        ImmutableArray<(Vector3 Center, Vector3 HalfExtents)> Bounds,
        int VertexCount,
        int IndexCount
    );
}

/// <summary>
/// A model on the GPU: the row of its first mesh, its ranges of the pools of the vertices and the indices, and the
/// material slot of each mesh.
/// </summary>
internal readonly record struct GpuModel(
    int FirstMesh,
    int FirstVertex,
    int VertexCount,
    int FirstIndex,
    int IndexCount,
    ImmutableArray<int> MaterialSlots
);
