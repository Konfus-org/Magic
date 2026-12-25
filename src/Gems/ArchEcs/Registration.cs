using Magic.Ecs;
using Magic.Projects;
using Magic.Threading;

namespace Magic.ArchEcs;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Ecs(services.Get<Threads>(), services.Get<ComponentDefinitions>()))
            .Provides<IEcs>(static services => services.Get<Ecs>());
}
