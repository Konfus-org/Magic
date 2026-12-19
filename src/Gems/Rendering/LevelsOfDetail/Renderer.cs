using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Keeps the levels of detail of the world's meshes on the GPU: the <see cref="GpuMeshLod"/> rows of each mesh, and the
/// indices of every level in one pool.
/// </summary>
/// <remarks>
/// <para>
/// A mesh that comes into the world gets one level at once: a pass copies its indices from the world's pool into this
/// gem's pool. Its model's other levels load on a worker, and go into the pool in a later frame.
/// </para>
/// <para>
/// The gem follows the version of each mesh of the world. When a mesh leaves the world, or a different mesh has its
/// index, the gem gives the levels of the old mesh back to the pool, where the next mesh takes their place.
/// </para>
/// <para>
/// The step runs on the render thread, once a frame.
/// </para>
/// <para>
/// The gem gives Core the extra vertices of the pruned levels (<see cref="IExtraVertices"/>), which Core puts after
/// each mesh's own vertices.
/// </para>
/// </remarks>
public sealed class Renderer : Disposable, IGem, IRender<GpuWorld, MeshLods>, IExtraVertices
{
    /// <summary>
    /// The threads in one row of the copy's dispatch: <c>COPY_WIDTH</c> in <c>LevelsOfDetail/CopyIndices.slang</c>.
    /// </summary>
    private const int CopyWidth = 65536;

    private const int MinPoolBytes = 1 << 20;

    private static readonly int _rowBytes = Unsafe.SizeOf<GpuMeshLod>();

    private static readonly GpuMeshLod[] _noLevels = new GpuMeshLod[GpuWorld.MaxLevels];

    private readonly Assets _assets;

    private readonly LevelsPreprocessor _preprocessor = new();

    private readonly ShaderEntry _copy;

    private readonly ConcurrentQueue<(
        Handle<Model> Model,
        int FirstMesh,
        uint Version,
        Result<ModelLevels> Levels
    )> _loaded = new();

    /// <summary>
    /// The levels that loaded and wait to go into the pool, with the row of their model's first mesh.
    /// </summary>
    private readonly Queue<(int FirstMesh, uint Version, ModelLevels Levels)> _waiting = new();

    /// <summary>
    /// The version of each mesh of the world whose levels this gem holds, by the mesh's index, or 0 for none.
    /// </summary>
    private readonly List<uint> _versions = [];

    /// <summary>
    /// Level 0 of each mesh in the pool, by the mesh's index.
    /// </summary>
    private readonly List<(int First, int Count)> _baseRanges = [];

    /// <summary>
    /// The other levels of each model in the pool, by the index of the model's first mesh.
    /// </summary>
    private readonly Dictionary<int, (int First, int Count)> _levelRanges = [];

    /// <summary>
    /// The indices of the meshes whose level 0 waits to be copied from the world's pool into this gem's pool.
    /// </summary>
    private readonly List<int> _uncopied = [];

    /// <summary>
    /// The ranges of the pool that are in use.
    /// </summary>
    private readonly RangeAllocator _indexRanges = new();

    private int _meshesVersion = -1;

    /// <summary>
    /// The <see cref="GpuWorld.MaxLevels"/> rows of each mesh of the world, by the mesh's index, as the GPU has them
    /// or gets them this frame.
    /// </summary>
    private readonly List<GpuMeshLod> _rows = [];

    /// <summary>
    /// The ranges of meshes whose rows changed since they were last sent.
    /// </summary>
    private readonly List<(int First, int Count)> _changed = [];

    public Renderer(Assets assets)
    {
        _assets = assets;
        _copy = ShaderEntry.Create(assets, "LevelsOfDetail/CopyIndices", "CopyIndices");
        Track(assets.Register(_preprocessor));
        Track(assets.Register(new CoarseGenerator(_preprocessor)));
    }

    public MeshLods? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        if (!graph.IsReady(frame, _copy))
            return null;

        TakeLoaded();
        ReadOnlySpan<WorldMesh> meshes = world.MeshList.Span;

        if (_meshesVersion != world.MeshesVersion)
        {
            _meshesVersion = world.MeshesVersion;
            Follow(meshes);
        }

        // The pool grows to hold the new meshes and what waits, so a growth copies the old contents once.
        long indices = _indexRanges.End;
        foreach ((int _, uint _, ModelLevels levels) in _waiting)
        {
            indices += levels.Indices.Length;
        }

        GpuBuffer pool = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "Level indices",
                indices * sizeof(uint),
                BufferUsages.Storage | BufferUsages.Index,
                MinPoolBytes
            )
        );
        GpuBuffer rows = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Mesh levels", (long)_rows.Count * _rowBytes, minBytes: MinPoolBytes)
        );
        if (frame.LacksResource)
            return null;

        graph.ReportUse(pool, (long)_indexRanges.UsedCount * sizeof(uint));

        // A failed upload has told the frame already. The rows of this frame's meshes must reach the GPU before the
        // culling reads them.
        bool isSent = (_uncopied.Count == 0 || CopyBaseLevels(frame, graph, world, pool)) && SendRows(graph, rows);
        if (!isSent)
            return null;

        // A row that is not sent here keeps its old levels on the GPU, which still hold, and is sent next frame.
        SendLevels(graph, pool, meshes);
        SendRows(graph, rows);

        return new MeshLods(rows, pool);
    }

    public async Task<Result<ImmutableArray<ReadOnlyMemory<Vertex>>>> LoadExtraVerticesAsync(
        Handle<Model> model,
        Model loaded,
        CancellationToken cancel
    )
    {
        Result<ModelLevels> levels = await _assets
            .LoadPreprocessedAsync(model, _preprocessor, cancel)
            .ConfigureAwait(false);

        return levels.Ok ? levels.Value.CreateExtraVertices(loaded) : Result.Failure(levels.Error);
    }

    /// <summary>
    /// Moves the levels that loaded to <see cref="_waiting"/>. A model whose levels were not made keeps level 0 alone.
    /// </summary>
    private void TakeLoaded()
    {
        while (
            _loaded.TryDequeue(out (Handle<Model> Model, int FirstMesh, uint Version, Result<ModelLevels> Levels) done)
        )
        {
            if (done.Levels.Ok)
            {
                _waiting.Enqueue((done.FirstMesh, done.Version, done.Levels.Value));

                continue;
            }

            string name = _assets.GetPath(done.Model) ?? $"model {done.Model.Id}";
            Log.Error($"The levels of detail of {name} were not made, so it draws at full detail: {done.Levels.Error}");
        }
    }

    /// <summary>
    /// Records the copies of level 0 of the meshes that came into the world, from the world's pool into this gem's
    /// pool.
    /// </summary>
    /// <returns>False when the copy's constants could not be sent; the copies are tried again next frame.</returns>
    private bool CopyBaseLevels(in RenderFrame frame, RenderGraph graph, in GpuWorld world, GpuBuffer pool)
    {
        CopyIndicesConstants row = new() { Source = world.Indices.Id, Destination = pool.Id };
        GpuBuffer constants = graph.GetConstants(frame, "Level copy", row);
        if (frame.LacksResource)
            return false;

        // Meshes that are one after the other in both pools are one copy.
        ReadOnlySpan<WorldMesh> meshes = world.MeshList.Span;
        (int Source, int Destination, int Count) copy = default;
        foreach (int index in _uncopied)
        {
            // A mesh that left before its copy has no level.
            if (index >= _baseRanges.Count || _baseRanges[index].Count == 0)
                continue;

            (int first, int count) = _baseRanges[index];
            if (copy.Source + copy.Count == meshes[index].FirstIndex && copy.Destination + copy.Count == first)
            {
                copy.Count += count;

                continue;
            }

            RecordCopy(graph, world, pool, constants, copy);
            copy = (meshes[index].FirstIndex, first, count);
        }

        RecordCopy(graph, world, pool, constants, copy);
        _uncopied.Clear();

        return true;
    }

    private void RecordCopy(
        RenderGraph graph,
        in GpuWorld world,
        GpuBuffer pool,
        GpuBuffer constants,
        (int Source, int Destination, int Count) copy
    )
    {
        if (copy.Count == 0)
            return;

        graph
            .Compute(
                "Copy level 0",
                _copy,
                new GpuConstants(constants.Id, (uint)copy.Source, (uint)copy.Destination, (uint)copy.Count),
                RenderStage.Prepare
            )
            .Reads(constants, world.Indices)
            .Writes(pool)
            .DispatchOver(Math.Min(copy.Count, CopyWidth), (copy.Count + CopyWidth - 1) / CopyWidth);
    }

    /// <summary>
    /// Follows the meshes of the world. A mesh that left its index gives its levels back to the pool, and a mesh that
    /// came gets level 0 and starts to load its model's other levels.
    /// </summary>
    private void Follow(ReadOnlySpan<WorldMesh> meshes)
    {
        int count = Math.Max(meshes.Length, _versions.Count);
        while (_versions.Count < count)
        {
            _versions.Add(0);
            _rows.AddRange(_noLevels);
            _baseRanges.Add(default);
        }

        for (int index = 0; index < count; index++)
        {
            WorldMesh mesh = index < meshes.Length ? meshes[index] : default;
            if (_versions[index] == mesh.Version)
                continue;

            if (_versions[index] != 0)
                Drop(index);

            if (mesh.Version != 0)
                AddBaseLevel(index, mesh);

            _versions[index] = mesh.Version;
        }

        // The world's list ends earlier when its last meshes left.
        _versions.RemoveRange(meshes.Length, count - meshes.Length);
        _rows.RemoveRange(meshes.Length * GpuWorld.MaxLevels, (count - meshes.Length) * GpuWorld.MaxLevels);
        _baseRanges.RemoveRange(meshes.Length, count - meshes.Length);
        for (int i = _changed.Count - 1; i >= 0; i--)
        {
            (int first, int changed) = _changed[i];
            if (first >= meshes.Length)
                _changed.RemoveAt(i);
            else if (first + changed > meshes.Length)
                _changed[i] = (first, meshes.Length - first);
        }
    }

    /// <summary>
    /// Gives the levels of the mesh at <paramref name="index"/> back to the pool, and its model's other levels when
    /// it is the model's first mesh.
    /// </summary>
    private void Drop(int index)
    {
        (int first, int count) = _baseRanges[index];
        _indexRanges.Free(first, count);
        if (_levelRanges.Remove(index, out (int First, int Count) levels))
            _indexRanges.Free(levels.First, levels.Count);

        GetLevels(index).Clear();
        _baseRanges[index] = default;
        MarkChanged(index);
    }

    /// <summary>
    /// Gives the mesh that came to <paramref name="index"/> one level, its own indices, which a pass copies from the
    /// world's pool; and starts to load the other levels of a new model.
    /// </summary>
    private void AddBaseLevel(int index, in WorldMesh mesh)
    {
        int first = _indexRanges.Allocate(mesh.IndexCount);
        _baseRanges[index] = (first, mesh.IndexCount);
        Span<GpuMeshLod> levels = GetLevels(index);
        levels.Clear();
        levels[0] = new GpuMeshLod
        {
            FirstIndex = (uint)first,
            IndexCount = (uint)mesh.IndexCount,
            LevelCount = 1,
        };
        MarkChanged(index);

        _uncopied.Add(index);

        // A model's meshes come into the world together, its first mesh first.
        if (mesh.Index == 0)
            LoadAsync(mesh.Model, index, mesh.Version).FireAndForget();
    }

    /// <summary>
    /// The rows of the mesh at <paramref name="index"/>.
    /// </summary>
    private Span<GpuMeshLod> GetLevels(int index) =>
        CollectionsMarshal.AsSpan(_rows).Slice(index * GpuWorld.MaxLevels, GpuWorld.MaxLevels);

    /// <summary>
    /// Marks the rows of the mesh at <paramref name="index"/> to be sent.
    /// </summary>
    private void MarkChanged(int index)
    {
        if (_changed.Count > 0 && _changed[^1].First + _changed[^1].Count == index)
            _changed[^1] = (_changed[^1].First, _changed[^1].Count + 1);
        else
            _changed.Add((index, 1));
    }

    /// <summary>
    /// Copies the levels that wait into the pool, as many as the upload ring holds, and adds them to their meshes'
    /// rows.
    /// </summary>
    private void SendLevels(RenderGraph graph, GpuBuffer pool, ReadOnlySpan<WorldMesh> meshes)
    {
        while (_waiting.TryPeek(out (int FirstMesh, uint Version, ModelLevels Levels) next))
        {
            // The levels of a model that left the world while they loaded are for no mesh.
            if (next.FirstMesh >= _versions.Count || _versions[next.FirstMesh] != next.Version)
            {
                _waiting.Dequeue();

                continue;
            }

            int levelFirst = _indexRanges.Allocate(next.Levels.Indices.Length);
            if (!graph.Upload(pool, next.Levels.Indices.AsSpan(), (ulong)levelFirst * sizeof(uint)))
            {
                _indexRanges.Free(levelFirst, next.Levels.Indices.Length);

                break;
            }

            _levelRanges[next.FirstMesh] = (levelFirst, next.Levels.Indices.Length);
            _waiting.Dequeue();
            int meshCount = 0;
            foreach (LevelRange level in next.Levels.Levels)
            {
                // A level whose extra vertices are not in the world's pool would draw other meshes' vertices. Core
                // logged why they are not there.
                int extra = next.Levels.VertexCounts[level.Mesh];
                if (extra > 0 && meshes[next.FirstMesh + level.Mesh].ExtraVertexCount != extra)
                    continue;

                Span<GpuMeshLod> levels = GetLevels(next.FirstMesh + level.Mesh);
                uint levelCount = levels[0].LevelCount;
                levels[(int)levelCount] = new GpuMeshLod
                {
                    FirstIndex = (uint)(levelFirst + level.FirstIndex),
                    IndexCount = (uint)level.IndexCount,
                    Error = level.Error,
                };
                levels[0].LevelCount = levelCount + 1;
                meshCount = Math.Max(meshCount, level.Mesh + 1);
            }

            _changed.Add((next.FirstMesh, meshCount));
        }
    }

    /// <summary>
    /// Sends the rows that changed.
    /// </summary>
    /// <returns>False when the upload ring has no room; the rows that were not sent are sent next frame.</returns>
    private bool SendRows(RenderGraph graph, GpuBuffer rows)
    {
        while (_changed.Count > 0)
        {
            (int first, int count) = _changed[^1];
            if (
                !graph.Upload(
                    rows,
                    CollectionsMarshal.AsSpan(_rows).Slice(first * GpuWorld.MaxLevels, count * GpuWorld.MaxLevels),
                    (ulong)first * GpuWorld.MaxLevels * (ulong)_rowBytes
                )
            )
                return false;

            _changed.RemoveAt(_changed.Count - 1);
        }

        return true;
    }

    private async Task LoadAsync(Handle<Model> model, int firstMesh, uint version) =>
        _loaded.Enqueue(
            (
                model,
                firstMesh,
                version,
                await _assets.LoadPreprocessedAsync(model, _preprocessor, CancellationToken.None).ConfigureAwait(false)
            )
        );
}
