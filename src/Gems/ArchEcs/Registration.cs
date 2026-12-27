using Magic.Ecs;
using Magic.Projects;
using Magic.Threading;

namespace Magic.ArchEcs;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides<IEcs>(static services => new Ecs(services.Get<Threads>()));
}
