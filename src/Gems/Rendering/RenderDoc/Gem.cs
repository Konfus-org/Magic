using Magic.Platform;
using Magic.Projects;

namespace Magic.RenderDoc;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(services.Get<App>(), services.Find<IWindow>()))
            .Command(static made => made.Captures.Create());
}
