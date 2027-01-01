using Magic.Debugging;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Worlds;

// The streaming of a run whose project lists no gem for it: each domain with bounds loads when its realm opens, and
// stays.
internal sealed class LoadAllStreaming(Log log) : IWorldStreaming
{
    private LoadedRealm? _realm;

    public void Update(World world, in Frame frame)
    {
        if (ReferenceEquals(world.Realm, _realm))
            return;

        _realm = world.Realm;
        foreach (RealmDomain entry in _realm?.Domains ?? [])
        {
            if (entry.Bounds is { } bounds)
                LoadAsync(world, entry.Domain, bounds).FireAndForget(log);
        }
    }

    private async Task LoadAsync(World world, AssetHandle<Domain> domain, Bounds bounds)
    {
        Result<LoadedDomain> loaded = await world
            .LoadAsync(domain, bounds.Min, progress: null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!loaded.Ok)
            log.Error($"The domain at {bounds.Min} of the realm did not load: {loaded.Error}");
    }
}
