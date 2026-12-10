using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Keeps the levels of detail of the scene's meshes on the GPU: a <c>GpuMeshLods</c> row for each mesh, and the
/// indices of every level in one pool.
/// </summary>
/// <remarks>
/// <para>
/// A mesh that comes into the scene gets one level at once: a pass copies its indices from the scene's pool into this
/// gem's pool. Its model's other levels load on a worker, and go into the pool in a later frame. The pools only grow.
/// </para>
/// <para>
/// The step runs on the render thread, once a frame.
/// </para>
/// </remarks>
public sealed class Renderer : Disposable, IRender<LodInputs, MeshLods>
{
    /// <summary>
    /// The threads in one row of the copy's dispatch: <c>COPY_WIDTH</c> in <c>LevelsOfDetail/CopyIndices.slang</c>.
    /// </summary>
    private const int CopyWidth = 65536;

    private const int MinPoolBytes = 1 << 20;

    private static readonly int _rowBytes = Unsafe.SizeOf<GpuMeshLods>();

    private readonly Assets _assets;

    private readonly IGraphicsApi _gpu;

    private readonly LevelsPreprocessor _preprocessor = new();

    private readonly ShaderEntry _copy;

    private readonly ConcurrentQueue<(Handle<Model> Model, Result<ModelLevels> Levels)> _loaded = new();

    /// <summary>
    /// The levels that loaded and wait to go into the pool, with the row of their model's first mesh.
    /// </summary>
    private readonly Queue<(int FirstMesh, ModelLevels Levels)> _waiting = new();

    /// <summary>
    /// The row of each model's first mesh, by the model's id.
    /// </summary>
    private readonly Dictionary<ulong, int> _firstMeshes = [];

    /// <summary>
    /// The row of each mesh of the scene, by the mesh's index, as the GPU has it or gets it this frame.
    /// </summary>
    private readonly List<GpuMeshLods> _rows = [];

    /// <summary>
    /// The ranges of <see cref="_rows"/> that changed since they were last sent.
    /// </summary>
    private readonly List<(int First, int Count)> _changed = [];

    /// <summary>
    /// The indices in the pool.
    /// </summary>
    private int _indexCount;

    internal Renderer(Assets assets, IGraphicsApi gpu)
    {
        _assets = assets;
        _gpu = gpu;
        _copy = PassShaders.GetEntry(assets, "LevelsOfDetail/CopyIndices", "CopyIndices", ShaderStage.Compute);
        Track(assets.Register(_preprocessor));
    }

    public MeshLods? Render(in RenderFrame frame, RenderGraph graph, in LodInputs input)
    {
        GpuState shader = _gpu.GetState(_copy);
        if (shader == GpuState.Failed)
        {
            frame.Fail(
                RenderFailure.Shader,
                "The levels of detail are not made",
                "the shader that copies level 0 was not built."
            );

            return null;
        }

        if (shader != GpuState.Ready)
            return null;

        TakeLoaded();
        ReadOnlySpan<SceneMesh> meshes = input.Scene.MeshList.Span;

        // The pool grows to hold the new meshes and what waits, so a growth copies the old contents once.
        long indices = _indexCount;
        for (int i = _rows.Count; i < meshes.Length; i++)
        {
            indices += meshes[i].IndexCount;
        }

        foreach ((int _, ModelLevels levels) in _waiting)
        {
            indices += levels.Indices.Length;
        }

        Result<GpuBuffer> pool = _gpu.GetBuffer(Describe("Level indices", indices * sizeof(uint), BufferUsages.Index));
        Result<GpuBuffer> rows = _gpu.GetBuffer(Describe("Mesh levels", (long)meshes.Length * _rowBytes, 0));
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Level copy", Unsafe.SizeOf<CopyIndicesConstants>())
        );
        Result found = Result.FindFailure(pool, rows, constants);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The levels of detail are not on the GPU", found.Error);

            return null;
        }

        // A failed upload has told the frame already. The rows of this frame's meshes must reach the GPU before the
        // culling reads them.
        bool isSent =
            (_rows.Count == meshes.Length || CopyBaseLevels(graph, input.Scene, pool.Value, constants.Value))
            && SendRows(graph, rows.Value);
        if (!isSent)
            return null;

        // A row that is not sent here keeps its old levels on the GPU, which still hold, and is sent next frame.
        SendLevels(graph, pool.Value);
        SendRows(graph, rows.Value);

        return new MeshLods(rows.Value, pool.Value);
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

    /// <summary>
    /// Moves the levels that loaded to <see cref="_waiting"/>. A model whose levels were not made keeps level 0 alone.
    /// </summary>
    private void TakeLoaded()
    {
        while (_loaded.TryDequeue(out (Handle<Model> Model, Result<ModelLevels> Levels) done))
        {
            if (done.Levels.Ok)
            {
                _waiting.Enqueue((_firstMeshes[done.Model.Id], done.Levels.Value));

                continue;
            }

            string name = _assets.GetPath(done.Model) ?? $"model {done.Model.Id}";
            Log.Error($"The levels of detail of {name} were not made, so it draws at full detail: {done.Levels.Error}");
        }
    }

    /// <summary>
    /// Gives each mesh that came into the scene one level, its own indices, copied from the scene's pool; and starts
    /// to load the levels of each new model.
    /// </summary>
    /// <returns>False when the copy's constants could not be sent; the new meshes are tried again next frame.</returns>
    private bool CopyBaseLevels(RenderGraph graph, in GpuScene scene, GpuBuffer pool, GpuBuffer constants)
    {
        CopyIndicesConstants row = new() { Source = scene.Indices.Id, Destination = pool.Id };
        if (!graph.Upload(constants, [row]))
            return false;

        // The scene's pool holds its meshes one after the other, in their order, so the new meshes are one range.
        ReadOnlySpan<SceneMesh> meshes = scene.MeshList.Span;
        int firstMesh = _rows.Count;
        int source = meshes[firstMesh].FirstIndex;
        int count = meshes[^1].FirstIndex + meshes[^1].IndexCount - source;
        if (count > 0)
        {
            graph
                .Compute(
                    "Copy level 0",
                    _copy,
                    new GpuConstants(constants.Id, (uint)source, (uint)_indexCount, (uint)count),
                    RenderStage.Prepare
                )
                .Reads(scene.Indices)
                .Writes(pool)
                .DispatchOver(Math.Min(count, CopyWidth), (count + CopyWidth - 1) / CopyWidth);
        }

        for (int i = firstMesh; i < meshes.Length; i++)
        {
            SceneMesh mesh = meshes[i];
            GpuMeshLods lods = new() { LevelCount = 1 };
            lods.Levels[0] = new GpuMeshLod
            {
                FirstIndex = (uint)(_indexCount + mesh.FirstIndex - source),
                IndexCount = (uint)mesh.IndexCount,
            };
            _rows.Add(lods);

            // A model's meshes come into the scene together, its first mesh first.
            if (mesh.Index == 0)
            {
                _firstMeshes[mesh.Model.Id] = i;
                LoadAsync(mesh.Model).FireAndForget();
            }
        }

        _changed.Add((firstMesh, meshes.Length - firstMesh));
        _indexCount += count;

        return true;
    }

    /// <summary>
    /// Copies the levels that wait into the pool, as many as the upload ring holds, and adds them to their meshes' rows.
    /// </summary>
    private void SendLevels(RenderGraph graph, GpuBuffer pool)
    {
        while (
            _waiting.TryPeek(out (int FirstMesh, ModelLevels Levels) next)
            && graph.Upload(pool, next.Levels.Indices.AsSpan(), (ulong)_indexCount * sizeof(uint))
        )
        {
            _waiting.Dequeue();
            Span<GpuMeshLods> rows = CollectionsMarshal.AsSpan(_rows);
            int meshCount = 0;
            foreach (LevelRange level in next.Levels.Levels)
            {
                ref GpuMeshLods lods = ref rows[next.FirstMesh + level.Mesh];
                lods.Levels[(int)lods.LevelCount] = new GpuMeshLod
                {
                    FirstIndex = (uint)(_indexCount + level.FirstIndex),
                    IndexCount = (uint)level.IndexCount,
                    Error = level.Error,
                };
                lods.LevelCount++;
                meshCount = Math.Max(meshCount, level.Mesh + 1);
            }

            _changed.Add((next.FirstMesh, meshCount));
            _indexCount += next.Levels.Indices.Length;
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
                    CollectionsMarshal.AsSpan(_rows).Slice(first, count),
                    (ulong)first * (ulong)_rowBytes
                )
            )
                return false;

            _changed.RemoveAt(_changed.Count - 1);
        }

        return true;
    }

    private async Task LoadAsync(Handle<Model> model) =>
        _loaded.Enqueue(
            (
                model,
                await _assets.LoadPreprocessedAsync(model, _preprocessor, CancellationToken.None).ConfigureAwait(false)
            )
        );
}

/// <summary>
/// What the levels of detail take: the scene whose meshes they are of.
/// </summary>
public readonly record struct LodInputs(GpuScene Scene);

/// <summary>
/// The twin of <c>CopyIndicesConstants</c> in <c>LevelsOfDetail/CopyIndices.slang</c>: the heap ids of the two pools.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CopyIndicesConstants
{
    public uint Source;

    public uint Destination;
}
