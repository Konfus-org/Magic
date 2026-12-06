using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Magic.Assets;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.MeshTiles;

/// <summary>
/// Cuts each large mesh of a static entity into the tiles of its domain's grid as the domain loads, and gives the
/// entity the tiled model, whose tiles the renderer draws, culls and shadows one by one.
/// </summary>
/// <remarks>
/// <para>
/// An entity is static when it has <see cref="Tag.Static"/>: it never moves, so its tiles may hold where it stands. A
/// mesh whose world bounds fit in one tile is not cut. Each triangle goes to the tile that holds its centre, along the
/// world's x and z, and each tile becomes a mesh of its own with the vertices that its triangles use. A tile keeps the
/// material slot of its mesh.
/// </para>
/// <para>
/// The levels of detail of the meshes keep each mesh's border (meshopt_SimplifyLockBorder), so the tiles do not crack
/// apart at a level. The cut starts as soon as the domain is read, and the entities get their tiled models when the
/// domain arrived, under the cover. A tiled model is registered in memory, by its model and its transform, while an
/// entity of the world draws it; a domain that loads again cuts its meshes again.
/// </para>
/// </remarks>
public sealed class Tiler : Disposable, IHookIntoDomainLoading
{
    /// <summary>
    /// The most triangles that a node of tiles holds before it splits into its quarters, down to one tile.
    /// </summary>
    private const int TrianglesPerTile = 8192;

    /// <summary>
    /// Raised when the cut makes other tiles of the same mesh. It is part of each tiled model's path, as is the version
    /// of the mesh's model: the levels of detail of a tile are cached by its path, so a change to either gets new ones.
    /// </summary>
    private const int CutVersion = 1;

    /// <summary>
    /// The tiles along each side of a domain's chunk, so a tile is the chunk's size over this: 4 makes tiles of 32 m.
    /// A mesh that fits in one tile is not cut.
    /// </summary>
    private const int TilesPerChunk = 4;

    private readonly AssetManager _assets;

    private readonly World _world;

    private readonly Threads _threads;

    /// <summary>
    /// The cut of each static mesh and transform that the world holds or loads. Game thread.
    /// </summary>
    private readonly Dictionary<TileKey, Task<Tiled>> _tiled = [];

    /// <summary>
    /// Stops the cuts when the gem goes. A cut does not take the token of the load that started it: a later load may
    /// use the same cut, after the first load was cancelled.
    /// </summary>
    private readonly CancellationTokenSource _stop = new();

    internal Tiler(AssetManager assets, World world, Threads threads)
    {
        _assets = assets;
        _world = world;
        _threads = threads;

        // The cuts that run and the tiled models that are registered when the gem goes.
        Track(() =>
        {
            _stop.Cancel();
            foreach (Task<Tiled> tiling in _tiled.Values)
            {
                if (tiling.IsCompletedSuccessfully)
                    tiling.Result.Registration?.Dispose();
            }

            _stop.Dispose();
        });
    }

    public Task OnDomainReadAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
    {
        // An entity of a save draws its tiled model already, which only a cut in this run registers: the load waits
        // for its cut before the renderer prepares the models.
        List<Task<Tiled>> drawnAlready = [];
        foreach (ImmutableArray<IComponent> components in entities)
        {
            if (GetStaticRenderer(components) is not { } found)
                continue;

            TileKey key = found.Key;
            // A cut that failed in an earlier load is made again; its fault was logged when its domain arrived.
            if (!_tiled.TryGetValue(key, out Task<Tiled>? tiling) || tiling.IsFaulted)
            {
                tiling = Task.Run(() => TileAsync(key, _stop.Token), _stop.Token);
                _tiled[key] = tiling;
            }

            if (found.IsTiled)
                drawnAlready.Add(tiling);
        }

        return WaitForCutsAsync(drawnAlready);
    }

    public async Task OnDomainArrivedAsync(CancellationToken cancel)
    {
        // Each cut, waited for without its exception: a cut that failed is logged with its model, draws untiled, and
        // goes below, so the next load of its domain cuts it again.
        KeyValuePair<TileKey, Task<Tiled>>[] cuts = [.. _tiled];
        Dictionary<TileKey, Tiled> done = [];
        foreach ((TileKey key, Task<Tiled> tiling) in cuts)
        {
            await ((Task)tiling).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (tiling.IsCompletedSuccessfully)
                done[key] = await tiling.ConfigureAwait(false);
            else if (tiling.Exception is { } fault)
                Log.Error($"The static model {key.Model.Id} was not cut into tiles: {fault.InnerException}");
        }

        await _threads.Enter(EngineThread.Game);

        Dictionary<TileKey, Handle<Model>> tiled = [];
        foreach ((TileKey key, Tiled cut) in done)
        {
            if (cut.Model != Handle<Model>.None)
                tiled[key] = cut.Model;
        }

        List<(Entity Entity, Renderer Renderer, Handle<Model> Source)> changes = [];

        // An entity of a save whose cut failed draws its source model again, as the tiled model is not registered.
        List<(Entity Entity, Renderer Renderer)> untiled = [];
        foreach (EcsChunk<Tags, Renderer> chunk in _world.Query<Tags, Renderer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!chunk.First[i].Has(Tag.Static) || !_world.Has<Transform>(entity))
                    continue;

                Handle<Model> source = _world.Has<TiledFrom>(entity)
                    ? _world.Get<TiledFrom>(entity).Model
                    : chunk.Second[i].Model;
                TileKey key = new(source, _world.Get<Transform>(entity));
                if (tiled.TryGetValue(key, out Handle<Model> model))
                    changes.Add((entity, chunk.Second[i] with { Model = model }, source));
                else if (_world.Has<TiledFrom>(entity))
                    untiled.Add((entity, chunk.Second[i] with { Model = source }));
            }
        }

        foreach ((Entity entity, Renderer renderer) in untiled)
        {
            _world.Set(entity, renderer);
            _world.Remove<TiledFrom>(entity);
        }

        HashSet<TileKey> used = [];
        foreach ((Entity entity, Renderer renderer, Handle<Model> source) in changes)
        {
            _world.Set(entity, renderer);
            _world.Set(entity, new TiledFrom { Model = source });
            used.Add(new TileKey(source, _world.Get<Transform>(entity)));
        }

        // A cut that no entity of the arrived world draws, or that failed, goes, with its tiled model's memory: a domain
        // that loads again cuts its meshes again.
        foreach ((TileKey key, Task<Tiled> tiling) in cuts)
        {
            if (used.Contains(key))
                continue;

            if (done.TryGetValue(key, out Tiled cut))
                cut.Registration?.Dispose();

            // A later load may have made the key's cut again meanwhile: that cut stays.
            if (_tiled.TryGetValue(key, out Task<Tiled>? held) && held == tiling)
                _tiled.Remove(key);
        }
    }

    /// <summary>
    /// Returns when <paramref name="cuts"/> are done, also when one failed: the arrival logs each failed cut one time.
    /// </summary>
    private static async Task WaitForCutsAsync(List<Task<Tiled>> cuts) =>
        await ((Task)Task.WhenAll(cuts)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    /// <summary>
    /// The source model and transform of an entity that is static and draws a model, and whether it draws its tiled
    /// model already, as an entity of a save does; null for any other.
    /// </summary>
    private static (TileKey Key, bool IsTiled)? GetStaticRenderer(ImmutableArray<IComponent> components)
    {
        bool isStatic = false;
        Renderer? renderer = null;
        TiledFrom? tiledFrom = null;
        Transform transform = new();
        foreach (IComponent component in components)
        {
            if (component is Tags tags)
                isStatic = tags.Has(Tag.Static);
            else if (component is Renderer drawn)
                renderer = drawn;
            else if (component is TiledFrom from)
                tiledFrom = from;
            else if (component is Transform placed)
                transform = placed;
        }

        if (!isStatic || renderer is not { } held || held.Model == Handle<Model>.None)
            return null;

        return tiledFrom is { } source
            ? (new TileKey(source.Model, transform), true)
            : (new TileKey(held.Model, transform), false);
    }

    /// <summary>
    /// Adds the tiles of <paramref name="mesh"/> to <paramref name="tiles"/>: each triangle in the tile that holds its
    /// centre along the world's x and z, and each tile with the vertices that its triangles use. A mesh in one tile
    /// goes in whole.
    /// </summary>
    private static void Cut(Mesh mesh, in Matrix4x4 worldFromModel, float tile, List<Mesh> tiles)
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        ReadOnlySpan<uint> indices = mesh.Indices.Span;
        Dictionary<(int X, int Z), List<int>> triangles = [];
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            Vector3 centre =
                (
                    vertices[(int)indices[i]].Position
                    + vertices[(int)indices[i + 1]].Position
                    + vertices[(int)indices[i + 2]].Position
                ) / 3;
            Vector3 world = Vector3.Transform(centre, worldFromModel);
            (int X, int Z) cell = ((int)MathF.Floor(world.X / tile), (int)MathF.Floor(world.Z / tile));
            if (!triangles.TryGetValue(cell, out List<int>? list))
            {
                list = [];
                triangles[cell] = list;
            }

            list.Add(i);
        }

        if (triangles.Count <= 1)
        {
            tiles.Add(mesh);

            return;
        }

        // The tiles join into the nodes of a quadtree over the tile grid, so that each holds no more than
        // TrianglesPerTile triangles where the mesh is dense and a node can be as large as the mesh where it is not.
        int lowX = int.MaxValue;
        int lowZ = int.MaxValue;
        int highX = int.MinValue;
        int highZ = int.MinValue;
        foreach ((int X, int Z) cell in triangles.Keys)
        {
            lowX = Math.Min(lowX, cell.X);
            lowZ = Math.Min(lowZ, cell.Z);
            highX = Math.Max(highX, cell.X);
            highZ = Math.Max(highZ, cell.Z);
        }

        // The root starts on a chunk's corner, so that each node as large as a chunk or larger lies on the chunk grid,
        // and its side is the power of two of tiles that holds the mesh.
        int rootX = AlignDown(lowX, TilesPerChunk);
        int rootZ = AlignDown(lowZ, TilesPerChunk);
        int side = (int)BitOperations.RoundUpToPowerOf2((uint)(Math.Max(highX - rootX, highZ - rootZ) + 1));
        List<List<int>> nodes = [];
        Join([.. triangles.Keys.Order()], triangles, rootX, rootZ, side, nodes);

        // Each triangle must land in one node; a cut that loses one keeps the mesh whole, and says so. A root that did
        // not cover the mesh lost tiles once.
        int joined = 0;
        foreach (List<int> node in nodes)
        {
            joined += node.Count;
        }

        if (joined != indices.Length / 3)
        {
            Log.Error(
                $"A static mesh was not cut into tiles: {joined} of its {indices.Length / 3} triangles fell in a tile."
            );
            tiles.Add(mesh);

            return;
        }

        int[] remap = new int[vertices.Length];
        Array.Fill(remap, -1);
        foreach (List<int> starts in nodes)
        {
            List<Vertex> used = [];
            uint[] tileIndices = new uint[starts.Count * 3];
            for (int t = 0; t < starts.Count; t++)
            {
                for (int corner = 0; corner < 3; corner++)
                {
                    int vertex = (int)indices[starts[t] + corner];
                    if (remap[vertex] < 0)
                    {
                        remap[vertex] = used.Count;
                        used.Add(vertices[vertex]);
                    }

                    tileIndices[(t * 3) + corner] = (uint)remap[vertex];
                }
            }

            // The next tile starts from no vertex used.
            foreach (int start in starts)
            {
                remap[indices[start]] = -1;
                remap[indices[start + 1]] = -1;
                remap[indices[start + 2]] = -1;
            }

            tiles.Add(
                new Mesh
                {
                    Vertices = used.ToArray(),
                    Indices = tileIndices,
                    MaterialSlot = mesh.MaterialSlot,
                }
            );
        }
    }

    /// <summary>
    /// The quadtree node of <paramref name="side"/> tiles at <paramref name="x"/>, <paramref name="z"/>: one tile of all
    /// the triangles of its <paramref name="cells"/> when they are few enough or the node is one tile, else its four
    /// quarters.
    /// </summary>
    private static void Join(
        List<(int X, int Z)> cells,
        Dictionary<(int X, int Z), List<int>> triangles,
        int x,
        int z,
        int side,
        List<List<int>> nodes
    )
    {
        if (cells.Count == 0)
            return;

        int count = 0;
        foreach ((int X, int Z) cell in cells)
        {
            count += triangles[cell].Count;
        }

        if (count <= TrianglesPerTile || side == 1)
        {
            List<int> node = new(count);
            foreach ((int X, int Z) cell in cells)
            {
                node.AddRange(triangles[cell]);
            }

            nodes.Add(node);

            return;
        }

        int half = side / 2;
        for (int quarter = 0; quarter < 4; quarter++)
        {
            int qx = x + (quarter % 2 * half);
            int qz = z + (quarter / 2 * half);
            List<(int X, int Z)> inside = cells.FindAll(cell =>
                cell.X >= qx && cell.X < qx + half && cell.Z >= qz && cell.Z < qz + half
            );
            Join(inside, triangles, qx, qz, half, nodes);
        }
    }

    /// <summary>
    /// The greatest multiple of <paramref name="side"/> at or under <paramref name="value"/>.
    /// </summary>
    private static int AlignDown(int value, int side) => (int)MathF.Floor(value / (float)side) * side;

    /// <summary>
    /// The tiled model of <paramref name="key"/>'s model where it stands, registered in memory, with its registration;
    /// none when no mesh of it spans more than one tile or the model does not load, which the log says.
    /// </summary>
    private async Task<Tiled> TileAsync(TileKey key, CancellationToken cancel)
    {
        float tile = Domain.ChunkSize / TilesPerChunk;
        Result<Model> loaded = await _assets.LoadAsync(key.Model, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
        {
            Log.Error($"The static model {key.Model.Id} was not cut into tiles: {loaded.Error}");

            return default;
        }

        Matrix4x4 worldFromModel = key.Transform.Matrix;
        List<Mesh> meshes = [];
        bool isCut = false;
        foreach (Mesh mesh in loaded.Value.Meshes)
        {
            int before = meshes.Count;
            Cut(mesh, worldFromModel, tile, meshes);
            isCut |= meshes.Count - before > 1;
        }

        if (!isCut)
            return default;

        Model tiled = new() { Meshes = [.. meshes], Origin = loaded.Value.Origin };
        string path = string.Create(
            CultureInfo.InvariantCulture,
            $"MeshTiles/{key.Model.Id:x16}/{_assets.GetVersion(key.Model):x16}/{CutVersion}/{key.Transform.Position}{key.Transform.Rotation}{key.Transform.Scale}/{tile}.model"
        );
        Subscription registration = _assets.Register(path, tiled);
        Log.Info(
            $"Cut the static model {_assets.GetPath(key.Model) ?? key.Model.Id.ToString(CultureInfo.InvariantCulture)} into {meshes.Count} tiles of {tile} m."
        );

        return new Tiled(_assets.Find<Model>(path), registration);
    }

    /// <summary>
    /// A static model where it stands.
    /// </summary>
    private readonly record struct TileKey(Handle<Model> Model, Transform Transform);

    /// <summary>
    /// A cut: the tiled model, and its registration, which the game thread disposes when no entity draws it. The default
    /// is a mesh that needs no cut.
    /// </summary>
    private readonly record struct Tiled(Handle<Model> Model, Subscription? Registration);
}
