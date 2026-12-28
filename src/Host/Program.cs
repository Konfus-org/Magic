using Magic.CLI;
using Magic.Development;

namespace Magic;

internal static class Program
{
    private static int Main(string[] commandLine)
    {
        using App app = new(new DevelopmentHost());

        // An exception that nothing caught, on any thread, crashes and leaves a crash file.
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
            app.Assert.Now($"Unhandled exception: {crash.ExceptionObject}");

        return LaunchOptions.Read(commandLine, app) ? app.Run() : 1;
    }
}
