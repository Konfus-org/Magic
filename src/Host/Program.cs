using Magic.CommandLine;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic;

internal static class Program
{
    private static int Main(string[] commandLine)
    {
        // An exception nothing caught, on any thread, crashes, leaving a crash file.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Assert.Now($"Unhandled exception: {e.ExceptionObject}");

        using IDisposable loadRecording = MetricsLog.RecordLoads();

        // What outlasts a run: the app, which the command line and the commands set, the settings, and the world as the
        // last run saved it.
        using App app = new();
        Terminal terminal = new();
        using Subscription terminalLog = terminal.Start();
        Log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        FileSystem files = new();
        Settings settings = new(app, files);
        Result read = Config.Read(commandLine, app, settings, files);
        if (!read.Ok)
        {
            Log.Critical($"Couldn't run the command line: {read.Error}");

            return 1;
        }

        // Only the command line gives the owner, which holds the input and the output to the end.
        terminal.IsOwned = app.Owner is not null;

        // The runs, each all new: a typed command that asks for another project, or a restart that the user or the
        // owner asks for, ends the run, and the next run starts new.
        Task<Result<byte[]>>? worldRestorePoint = null;
        while (true)
        {
            if (GetExitCode(app) is { } code)
                return code;

            Run.Play(app, settings, files, terminal, ref worldRestorePoint);
        }
    }

    /// <summary>
    /// The exit code of the process, or null while the app has a project to run.
    /// </summary>
    /// <remarks>
    /// It is 2 at the first error under --fail-on-error. With no project, a job such as new is done, or the project
    /// did not open: 1 if an error was logged, else 0. After an exit, it is 0.
    /// </remarks>
    private static int? GetExitCode(App app)
    {
        if (Log.HasFatalError)
        {
            Log.Critical($"Exiting with code 2 due to logged errors. Error count: {Log.ErrorCount}");

            return 2;
        }

        if (app.Project is null)
            return Log.ErrorCount == 0 ? 0 : 1;

        return app.IsExiting ? 0 : null;
    }
}
