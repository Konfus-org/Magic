using Magic.CommandLine;
using Magic.Debugging;
using Magic.Development;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic;

internal static class Program
{
    private static int Main(string[] commandLine)
    {
        // The log and the crash are first, so that each fault from here on is told. An exception nothing caught, on any
        // thread, crashes, leaving a crash file.
        Log log = ProcessLog.One;
        Assert assert = new(log);
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
            assert.Now($"Unhandled exception: {crash.ExceptionObject}");

        // What outlasts a run too: the app, which the command line and the commands set, the settings, the native
        // libraries, and the world as the last run saved it.
        using App app = new(log);
        using Terminal terminal = new(app, log);
        log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        FileSystem files = new();
        NativeLibraries natives = new();

        // With no run, no gem gives its types yet: Core's are enough for the project file and the file of the settings.
        JsonDialect json = JsonDialect.CreateCore();
        Settings settings = new(app, files, json, log);
        Result read = Config.Read(commandLine, app, settings, files, json, log);
        if (!read.Ok)
        {
            log.Critical($"Couldn't run the command line: {read.Error}");

            return 1;
        }

        // The runs, each all new: a typed command that asks for another project, or a restart that the user or the
        // owner asks for, ends the run, and the next run starts new.
        Task<Result<byte[]>>? worldRestorePoint = null;
        while (true)
        {
            if (GetExitCode(app, log) is { } code)
                return code;

            Run.Play(app, settings, files, natives, terminal, log, assert, ref worldRestorePoint);
        }
    }

    // The exit code of the process, or null while the app has a project to run. With no project, a job such as new is
    // done, or the project did not open.
    private static int? GetExitCode(App app, Log log)
    {
        if (log.HasFatalError)
        {
            log.Critical($"Exiting with code 2 due to logged errors. Error count: {log.ErrorCount}");

            return 2;
        }

        if (app.Project is null)
            return log.ErrorCount == 0 ? 0 : 1;

        return app.IsExiting ? 0 : null;
    }
}
