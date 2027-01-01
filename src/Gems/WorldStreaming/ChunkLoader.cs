using System.Numerics;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Utils;
using Magic.Worlds;
using Magic.WorldStreaming.Resources.Components;

namespace Magic.WorldStreaming;

/// <summary>
/// Loads the domain of each <see cref="Chunk"/> that the player is near, and unloads the ones that the player is far
/// from.
/// </summary>
/// <remarks>
/// It starts one load in each frame, the nearest chunk first, because the entities of a domain arrive in one frame.
/// Game thread.
/// </remarks>
internal sealed class ChunkLoader(World world, Log log)
{
    // A chunk unloads at this many times its distance. A player that goes to and fro at the distance thus does not
    // load the chunk again and again.
    private const float UnloadFactor = 1.25f;

    // Each chunk whose domain the gem loaded, loads or could not load, by its entity.
    private readonly Dictionary<Entity, LoadedChunk> _chunks = [];

    private readonly List<Entity> _gone = [];

    // The log has the warning that no entity is the player.
    private bool _hasNoPlayer;

    /// <summary>
    /// Unloads the chunks that are far from the player, and starts the load of the chunk that is missing and nearest.
    /// With no player, only the chunks that are gone or that changed unload.
    /// </summary>
    public void Update(in Frame _)
    {
        Vector3? player = world.Entities.FindPlayer()?.Position;
        foreach (LoadedChunk loaded in _chunks.Values)
        {
            loaded.Stays = false;
            if (loaded.Load is not { IsCompleted: true } load)
                continue;

            loaded.Load = null;
            if (load is { IsCompletedSuccessfully: true, Result: { Ok: true, Value: { } domain } })
                loaded.Domain = domain;
            else if (load.IsCompletedSuccessfully)
                log.Error($"The chunk at {loaded.Corner} did not load: {load.Result.Error}");
        }

        bool hasChunk = false;
        (Entity Entity, Chunk Chunk, Vector3 Corner)? nearest = null;
        float least = float.PositiveInfinity;
        foreach (EcsChunk<Chunk, Transform> chunks in world.Entities.Query<Chunk, Transform>())
        {
            hasChunk = true;
            for (int i = 0; i < chunks.Entities.Length; i++)
            {
                Chunk chunk = chunks.First[i];
                Vector3 corner = chunks.Second[i].Position;
                float distance = player is { } position
                    ? GetDistance(corner, chunk.Size, position)
                    : float.PositiveInfinity;
                if (_chunks.TryGetValue(chunks.Entities[i], out LoadedChunk? loaded))
                {
                    // A domain that the world unloaded, such as for another world, is not held here.
                    loaded.Stays =
                        loaded.Load is not null
                        || (
                            loaded.Asset == chunk.Domain
                            && loaded.Corner == corner
                            && (player is null || distance <= chunk.Distance * UnloadFactor)
                            && (loaded.Domain is null || world.Domains.Contains(loaded.Domain))
                        );
                }
                else if (distance <= chunk.Distance && distance < least)
                {
                    least = distance;
                    nearest = (chunks.Entities[i], chunk, corner);
                }
            }
        }

        foreach ((Entity entity, LoadedChunk loaded) in _chunks)
        {
            if (loaded.Stays)
                continue;

            _gone.Add(entity);
            if (loaded.Domain is { } domain)
                world.Unload(domain);
        }

        bool hasUnloaded = _gone.Count > 0;
        foreach (Entity entity in _gone)
        {
            _chunks.Remove(entity);
        }

        _gone.Clear();

        // After an unload, a chunk of this frame can be in a domain that is gone now.
        if (hasUnloaded)
            return;

        bool hasNoPlayer = hasChunk && player is null;
        if (hasNoPlayer && !_hasNoPlayer)
            log.Warn("No chunk loads, because no entity with a transform has the tag player.");

        _hasNoPlayer = hasNoPlayer;
        if (nearest is { } next)
        {
            _chunks[next.Entity] = new LoadedChunk(next.Chunk.Domain, next.Corner)
            {
                Load = world.LoadAsync(next.Chunk.Domain, next.Corner, progress: null, CancellationToken.None),
            };
        }
    }

    // The distance from the point to the nearest place of the cube at the corner, or 0 for a point in the cube.
    private static float GetDistance(Vector3 corner, float size, Vector3 point) =>
        Vector3.Max(Vector3.Max(corner - point, point - corner - new Vector3(size)), Vector3.Zero).Length();

    // A chunk whose domain the gem loaded, loads or could not load.
    private sealed class LoadedChunk(AssetHandle<Domain> asset, Vector3 corner)
    {
        public AssetHandle<Domain> Asset => asset;

        public Vector3 Corner => corner;

        // The load that runs; null when none does.
        public Task<Result<LoadedDomain>>? Load { get; set; }

        // Null while the load runs, and for a domain that did not load.
        public LoadedDomain? Domain { get; set; }

        // Set again in each frame.
        public bool Stays { get; set; }
    }
}
