using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Events;
using Magic.FileLog;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Setting;
using Magic.Worlds;

namespace Magic.ErrorReport;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.ErrorReportSettings, "Debug.ErrorReport")
            .Provides(static services => new ErrorReportWriter(
                services.Get<ErrorReportSettings>(),
                services.Get<App>(),
                services.Get<World>(),
                services.Get<Assets>(),
                services.Get<Settings>(),
                services.Get<IFileSystem>(),
                services.Get<Folders>(),
                services.Get<JsonDialect>(),
                services.Get<EventCoordinator>(),
                services.Get<DebugViews>(),
                services.Find<IPlatform>(),
                services.Get<LogFile>().Path,
                ReadSystem(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static services => new ReportWindow(
                services.Get<ErrorReportSettings>(),
                services.Get<ErrorReportWriter>(),
                services.Get<AppProcess>(),
                services.Get<World>(),
                services.Find<IDebugUI>(),
                services.Find<IInput>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<ErrorReportWriter>().Update)
            .Update(static services => services.Get<ReportWindow>().Update)
            .Command(static services => services.Get<ReportWindow>().CreateCommand());

    private static SystemDescription ReadSystem() =>
        new(
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount
        );
}
