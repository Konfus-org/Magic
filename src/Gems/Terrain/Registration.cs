using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.Terrain;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Component(Contracts.Default.Terrain)
            .Provides(static _ => new Sections())
            .Provides(static services => new SectionLoader(
                services.Get<Assets>(),
                services.Get<World>(),
                services.Get<Threads>(),
                services.Get<Sections>()
            ));
}
