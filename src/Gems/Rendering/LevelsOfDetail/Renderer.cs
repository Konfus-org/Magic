using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Keeps the levels of detail of the world's meshes on the GPU: the <see cref="GpuMeshLevel"/> rows of each mesh.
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
/// The feature runs on the render thread, once a frame.
/// </para>
/// </remarks>
internal sealed class Renderer : Disposable, IExtraGeometry
{
    private const int MinRowBytes = 1 << 20;

    private static readonly int _rowBytes = Unsafe.SizeOf<GpuMeshLevel>();

    private static readonly GpuMeshLevel[] _noLevels = new GpuMeshLevel[GpuWorld.MaxLevels];

    private readonly Assets _assets;

    private readonly Log _log;

    // The levels that loaded and wait to go into the rows, with the row of their model's first mesh.
    private readonly ConcurrentQueue<(
        AssetHandle<Model> Model,
        int FirstMesh,
        uint Version,
        Result<ModelLevels> Levels
    )> _loaded = new();

    // The version of each mesh of the world whose levels this gem holds, by the mesh's index, or 0 for none.
    private readonly List<uint> _versions = [];

    private int _meshesVersion = -1;

    // The GpuWorld.MaxLevels rows of each mesh of the world, by the mesh's index, as the GPU has them
    // or gets them this frame.
    private readonly List<GpuMeshLevel> _rows = [];

    // The ranges of meshes whose rows changed since they were last sent.
    private readonly List<(int First, int Count)> _changed = [];

    // Stops the loads of the levels when the gem goes.
    private readonly CancellationTokenSource _stop = new();

    public Renderer(Assets assets, Log log)
    {
        _assets = assets;
        _log = log;
        Track(() =>
        {
            _stop.Cancel();
            _stop.Dispose();
        });
    }

    public MeshLevels? RenderMeshLevels(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        ReadOnlySpan<WorldMesh> meshes = world.MeshList.Span;

        // Levels that land while the feature runs wait for the next frame: the rows of their meshes are sent first, and
        // a second copy to the same rows in one frame has no order.
        int loaded = _loaded.Count;
        if (_meshesVersion != world.MeshesVersion)
        {
            _meshesVersion = world.MeshesVersion;
            FollowMeshes(meshes);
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
        {
            _changed.Clear();
            if (_versions.Count > 0)
                _changed.Add((0, _versions.Count));
        }

        // A failed upload has told the frame already. The rows of this frame's meshes must reach the GPU before the
        // culling reads them.
        if (!SendRows(frame, graph, rows))
            return null;

        // A row that is not sent here keeps its old levels on the GPU, which still hold, and is sent next frame.
        AddLevels(meshes, loaded);
        SendRows(frame, graph, rows);

        return new MeshLevels(rows);
    }

    public async Task<Result<ImmutableArray<ExtraGeometry>>> LoadExtraGeometryAsync(
        AssetHandle<Model> model,
        Model loaded,
        CancellationToken cancel
    )
    {
        Result<ModelLevels> levels = await LoadLevelsAsync(model, cancel).ConfigureAwait(false);

        return levels.Ok ? levels.Value.CreateExtraGeometry(loaded) : Result.Failure(levels.Error);
    }

    // Writes the rows of a mesh: level 0, which is its own range of the world's indices, then levels, whose indices
    // follow it there. firstIndex is the index in the model's levels at which those of the mesh start.
    private static void WriteLevels(
        Span<GpuMeshLevel> rows,
        in WorldMesh mesh,
        ReadOnlySpan<LevelRange> levels,
        int firstIndex
    )
    {
        rows[0] = new GpuMeshLevel
        {
            FirstIndex = (uint)mesh.FirstIndex,
            IndexCount = (uint)mesh.IndexCount,
            LevelCount = (uint)mesh.LevelCount,
        };
        for (int i = 0; i < levels.Length; i++)
        {
            rows[i + 1] = new GpuMeshLevel
            {
                FirstIndex = (uint)(mesh.FirstIndex + mesh.IndexCount + levels[i].FirstIndex - firstIndex),
                IndexCount = (uint)levels[i].IndexCount,
                Error = levels[i].Error,
            };
        }
    }

    // Follows the meshes of the world. The rows of each index whose mesh changed are cleared, and a model that came
    // starts to load its levels.
    private void FollowMeshes(ReadOnlySpan<WorldMesh> meshes)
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

            // The cleared rows are sent, with those of the mesh before when they follow them.
            GetLevels(index).Clear();
            if (_changed.Count > 0 && _changed[^1].First + _changed[^1].Count == index)
                _changed[^1] = (_changed[^1].First, _changed[^1].Count + 1);
            else
                _changed.Add((index, 1));

            // A model's meshes come into the world together, its first mesh first.
            if (mesh.Version != 0 && mesh.Index == 0)
                LoadAsync(mesh.Model, index, mesh.Version).FireAndForget(_log);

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

    // The rows of the mesh at index.
    private Span<GpuMeshLevel> GetLevels(int index) =>
        CollectionsMarshal.AsSpan(_rows).Slice(index * GpuWorld.MaxLevels, GpuWorld.MaxLevels);

    // Adds the levels that loaded to their meshes' rows. A model whose levels were not made keeps level 0 alone. Level
    // 0 is the mesh's own range of the world's indices, and the indices of the other levels follow it there. A mesh
    // takes its levels only when Core placed them all, so that its count of levels is the count of draws that Core
    // gives each of its draw groups.
    private void AddLevels(ReadOnlySpan<WorldMesh> meshes, int count)
    {
        while (
            count-- > 0
            && _loaded.TryDequeue(
                out (AssetHandle<Model> Model, int FirstMesh, uint Version, Result<ModelLevels> Levels) next
            )
        )
        {
            if (!next.Levels.Ok)
            {
                string name = _assets.GetPath(next.Model) ?? $"model {next.Model.Id}";
                _log.Warn(
                    $"The levels of detail of {name} were not made, so it draws at full detail: {next.Levels.Error}"
                );

                continue;
            }

            // The levels of a model that left the world while they loaded are for no mesh.
            if (next.FirstMesh >= _versions.Count || _versions[next.FirstMesh] != next.Version)
                continue;

            ModelLevels made = next.Levels.Value;
            int meshCount = 0;
            for (int i = 0; i < made.VertexCounts.Length; i++)
            {
                // A mesh whose extra geometry is not in the world's pools draws itself: its levels would draw other
                // meshes' indices. Core logged why it is not there.
                int index = next.FirstMesh + i;
                WorldMesh mesh = meshes[index];
                (int firstIndex, int indexCount, int levelCount) = made.GetMeshLevels(i);
                if (
                    levelCount == 0
                    || mesh.Version != next.Version
                    || mesh.LevelCount != 1 + levelCount
                    || mesh.ExtraIndexCount != indexCount
                    || mesh.ExtraVertexCount != made.VertexCounts[i]
                )
                {
                    continue;
                }

                WriteLevels(GetLevels(index), mesh, made.GetLevels(i), firstIndex);
                meshCount = i + 1;
            }

            if (meshCount > 0)
                _changed.Add((next.FirstMesh, meshCount));
        }
    }

    // Sends the rows that changed.
    // Returns: False when the staging ring has no room; the rows that were not sent are sent next frame.
    private bool SendRows(in RenderFrame frame, RenderGraph graph, GpuBuffer rows)
    {
        while (_changed.Count > 0)
        {
            (int first, int count) = _changed[^1];
            if (
                !graph.Upload(
                    frame,
                    rows,
                    CollectionsMarshal.AsSpan(_rows).Slice(first * GpuWorld.MaxLevels, count * GpuWorld.MaxLevels),
                    (ulong)first * GpuWorld.MaxLevels * (ulong)_rowBytes
                )
            )
            {
                return false;
            }

            _changed.RemoveAt(_changed.Count - 1);
        }

        return true;
    }

    private Task<Result<ModelLevels>> LoadLevelsAsync(AssetHandle<Model> model, CancellationToken cancel) =>
        _assets.LoadAsync(_assets.GetGenerated<Model, ModelLevels>(model), null, cancel);

    private async Task LoadAsync(AssetHandle<Model> model, int firstMesh, uint version) =>
        _loaded.Enqueue((model, firstMesh, version, await LoadLevelsAsync(model, _stop.Token).ConfigureAwait(false)));
}
