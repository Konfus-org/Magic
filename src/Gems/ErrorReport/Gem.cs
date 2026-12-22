using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.ErrorReport;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(ErrorReportJson.Default);
        gem.Settings<ErrorReportSettings>(new("Debug.ErrorReport"));
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<ErrorReportSettings>(),
                services.Get<App>(),
                services.Get<World>(),
                services.Get<Assets>(),
                services.Get<Settings>(),
                services.Get<IFileSystem>(),
                services.Get<EventCoordinator>(),
                services.Get<DebugViews>(),
                services.Find<IDebugUI>(),
                services.Find<IInput>(),
                services.Find<IPlatform>()
            ))
            .Command(static made => made.Create());
    }
}
