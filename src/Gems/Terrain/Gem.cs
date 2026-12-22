using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.Terrain;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(TerrainJson.Default);
        gem.Component(TerrainJson.Default.Terrain);
        gem.EntryPoint(static services => new SectionLoader(
                services.Get<Assets>(),
                services.Get<World>(),
                services.Get<Threads>()
            ))
            .HookIntoDomainLoading(static made => made);
    }
}
