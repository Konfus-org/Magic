using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Keeps the levels of detail of the world's meshes on the GPU: the <see cref="GpuMeshLod"/> rows of each mesh.
/// </summary>
/// <remarks>
/// <para>
/// The gem gives Core the extra geometry of each mesh (<see cref="IExtraGeometry"/>): the extra vertices of the pruned
/// levels, and the indices of the levels. Core puts them after the mesh's own vertices and indices in the world's
/// pools, so the rows point into the world's indices, and level 0 is the mesh's own range.
/// </para>
/// <para>
/// A mesh that comes into the world has zero rows, and draws itself. Its model's levels load on a worker, and go into
/// its rows in a later frame.
/// </para>
/// <para>
/// The gem follows the version of each mesh of the world. When a mesh leaves the world, or a different mesh has its
/// index, the gem clears the rows of the index.
/// </para>
/// <para>
/// The step runs on the render thread, once a frame.
/// </para>
/// </remarks>
public sealed class Renderer : Disposable, IGem, IRender<GpuWorld, MeshLods>, IExtraGeometry
{
    private const int MinRowBytes = 1 << 20;

    private static readonly int _rowBytes = Unsafe.SizeOf<GpuMeshLod>();

    private static readonly GpuMeshLod[] _noLevels = new GpuMeshLod[GpuWorld.MaxLevels];

    private readonly Assets _assets;

    private readonly LevelsPreprocessor _preprocessor = new();

    private readonly ConcurrentQueue<(
        AssetHandle<Model> Model,
        int FirstMesh,
        uint Version,
        Result<ModelLevels> Levels
    )> _loaded = new();

    /// <summary>
    /// The levels that loaded and wait to go into the rows, with the row of their model's first mesh.
    /// </summary>
    private readonly Queue<(int FirstMesh, uint Version, ModelLevels Levels)> _waiting = new();

    /// <summary>
    /// The version of each mesh of the world whose levels this gem holds, by the mesh's index, or 0 for none.
    /// </summary>
    private readonly List<uint> _versions = [];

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

    /// <summary>
    /// Stops the loads of the levels when the gem goes.
    /// </summary>
    private readonly CancellationTokenSource _stop = new();

    public Renderer(Assets assets)
    {
        _assets = assets;
        Track(assets.Register(_preprocessor));
        Track(() =>
        {
            _stop.Cancel();
            _stop.Dispose();
        });
    }

    public MeshLods? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        TakeLoaded();
        ReadOnlySpan<WorldMesh> meshes = world.MeshList.Span;

        if (_meshesVersion != world.MeshesVersion)
        {
            _meshesVersion = world.MeshesVersion;
            Follow(meshes);
        }

        (GpuBuffer rows, bool isStale) = graph.GetKept(
            frame,
            BufferDescription.CreateGrowing(
                LevelsOfDetailResources.MeshLevels,
                (long)_rows.Count * _rowBytes,
                minBytes: MinRowBytes
            )
        );
        if (frame.LacksResource)
            return null;

        // A new buffer, or one that lost what the frames before sent, gets every row.
        if (isStale)
            MarkAllChanged();

        // A failed upload has told the frame already. The rows of this frame's meshes must reach the GPU before the
        // culling reads them.
        if (!SendRows(graph, rows))
            return null;

        // A row that is not sent here keeps its old levels on the GPU, which still hold, and is sent next frame.
        AddLevels(meshes);
        SendRows(graph, rows);

        return new MeshLods(rows);
    }

    public async Task<Result<ImmutableArray<ExtraGeometry>>> LoadExtraGeometryAsync(
        AssetHandle<Model> model,
        Model loaded,
        CancellationToken cancel
    )
    {
        Result<ModelLevels> levels = await _assets
            .LoadPreprocessedAsync(model, _preprocessor, cancel)
            .ConfigureAwait(false);

        return levels.Ok ? levels.Value.CreateExtraGeometry(loaded) : Result.Failure(levels.Error);
    }

    /// <summary>
    /// Moves the levels that loaded to <see cref="_waiting"/>. A model whose levels were not made keeps level 0 alone.
    /// </summary>
    private void TakeLoaded()
    {
        while (
            _loaded.TryDequeue(
                out (AssetHandle<Model> Model, int FirstMesh, uint Version, Result<ModelLevels> Levels) done
            )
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
    /// Follows the meshes of the world. The rows of each index whose mesh changed are cleared, and a model that came
    /// starts to load its levels.
    /// </summary>
    private void Follow(ReadOnlySpan<WorldMesh> meshes)
    {
        int count = Math.Max(meshes.Length, _versions.Count);
        while (_versions.Count < count)
        {
            _versions.Add(0);
            _rows.AddRange(_noLevels);
        }

        for (int index = 0; index < count; index++)
        {
            WorldMesh mesh = index < meshes.Length ? meshes[index] : default;
            if (_versions[index] == mesh.Version)
                continue;

            GetLevels(index).Clear();
            MarkChanged(index);

            // A model's meshes come into the world together, its first mesh first.
            if (mesh.Version != 0 && mesh.Index == 0)
                LoadAsync(mesh.Model, index, mesh.Version).FireAndForget();

            _versions[index] = mesh.Version;
        }

        // The world's list ends earlier when its last meshes left.
        _versions.RemoveRange(meshes.Length, count - meshes.Length);
        _rows.RemoveRange(meshes.Length * GpuWorld.MaxLevels, (count - meshes.Length) * GpuWorld.MaxLevels);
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
    /// Marks the rows of each mesh to be sent.
    /// </summary>
    private void MarkAllChanged()
    {
        _changed.Clear();
        if (_versions.Count > 0)
            _changed.Add((0, _versions.Count));
    }

    /// <summary>
    /// Adds the levels that wait to their meshes' rows. Level 0 is the mesh's own range of the world's indices, and
    /// the indices of the other levels follow it there. A mesh takes its levels only when Core placed them all, so
    /// that its count of levels is the count of draws that Core gives each of its draw groups.
    /// </summary>
    private void AddLevels(ReadOnlySpan<WorldMesh> meshes)
    {
        while (_waiting.TryDequeue(out (int FirstMesh, uint Version, ModelLevels Levels) next))
        {
            // The levels of a model that left the world while they loaded are for no mesh.
            if (next.FirstMesh >= _versions.Count || _versions[next.FirstMesh] != next.Version)
                continue;

            int meshCount = 0;
            for (int i = 0; i < next.Levels.VertexCounts.Length; i++)
            {
                // A mesh whose extra geometry is not in the world's pools draws itself: its levels would draw other
                // meshes' indices. Core logged why it is not there.
                int index = next.FirstMesh + i;
                WorldMesh mesh = meshes[index];
                (int firstIndex, int indexCount, int levelCount) = next.Levels.GetMeshLevels(i);
                if (
                    levelCount == 0
                    || mesh.Version != next.Version
                    || mesh.LevelCount != 1 + levelCount
                    || mesh.ExtraIndexCount != indexCount
                    || mesh.ExtraVertexCount != next.Levels.VertexCounts[i]
                )
                    continue;

                Span<GpuMeshLod> levels = GetLevels(index);
                levels[0] = new GpuMeshLod
                {
                    FirstIndex = (uint)mesh.FirstIndex,
                    IndexCount = (uint)mesh.IndexCount,
                    LevelCount = (uint)mesh.LevelCount,
                };
                int row = 1;
                foreach (LevelRange level in next.Levels.GetLevels(i))
                {
                    levels[row++] = new GpuMeshLod
                    {
                        FirstIndex = (uint)(mesh.FirstIndex + mesh.IndexCount + level.FirstIndex - firstIndex),
                        IndexCount = (uint)level.IndexCount,
                        Error = level.Error,
                    };
                }

                meshCount = i + 1;
            }

            if (meshCount > 0)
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

    private async Task LoadAsync(AssetHandle<Model> model, int firstMesh, uint version) =>
        _loaded.Enqueue(
            (
                model,
                firstMesh,
                version,
                await _assets.LoadPreprocessedAsync(model, _preprocessor, _stop.Token).ConfigureAwait(false)
            )
        );
}
