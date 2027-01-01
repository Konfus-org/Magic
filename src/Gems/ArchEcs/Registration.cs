using Magic.Ecs;
using Magic.Gem;
using Magic.Threading;

namespace Magic.ArchEcs;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new Ecs(services.Get<Threads>(), services.Get<ComponentTypes>()))
            .Provides<IEcs>(static services => services.Get<Ecs>());
}
