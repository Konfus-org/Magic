using Magic.Debugging;
using Magic.Development;

namespace Magic;

internal static class Program
{
    private static int Main(string[] commandLine)
    {
        using App app = new(commandLine, DevContext.Create());

        // An exception that nothing caught, on any thread, crashes and leaves a crash file.
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
            app.Services.Get<Assert>().Now($"Unhandled exception: {crash.ExceptionObject}");

        return app.Run();
    }
}
