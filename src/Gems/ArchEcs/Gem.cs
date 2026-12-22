using Magic.Ecs;
using Magic.Projects;
using Magic.Threading;

namespace Magic.ArchEcs;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(services.Get<Threads>()))
            .Provides<IEcs>(static made => made.Ecs);
}
