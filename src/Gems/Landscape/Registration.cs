using Magic.Debugging;
using Magic.Gem;
using Magic.Media;
using Magic.Worlds;

namespace Magic.Landscape;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Component(JsonTypes.Default.Terrain)
            .Provides(static services => new Sections(services.Get<Log>()))
            .Provides(static services => new SectionLoader(
                services.Get<Assets>(),
                services.Get<World>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<SectionLoader>().Update);
}
