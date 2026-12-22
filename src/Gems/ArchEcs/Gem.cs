using Magic.Projects;
using Magic.Threading;

namespace Magic.ArchEcs;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(services.Get<Threads>())).Ecs(static made => made.Ecs);
}
