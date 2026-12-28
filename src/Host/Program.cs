using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Magic.CLI;
using Magic.Debugging;
using Magic.Development;
using Magic.Files;
using Magic.Setting;
using Magic.Utils;

namespace Magic;

internal static class Program
{
    // Whether a changed setting restarts the run: a Release build, which a player runs, does not restart under the
    // player.
#if RELEASE
    private const bool CanRestart = false;
#else
    private const bool CanRestart = true;
#endif

    private static int Main(string[] commandLine)
    {
        // The log and the crash are first, so that each fault from here on is told. An exception nothing caught, on any
        // thread, crashes, leaving a crash file.
        TimeProvider time = TimeProvider.System;
        Log log = new(time);
        Folders folders = new(
            AppContext.BaseDirectory,
            BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : null,
            IFileSystem.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic")
        );
        Assert assert = new(folders, time, log);
        AppDomain.CurrentDomain.UnhandledException += (_, crash) =>
            assert.Now($"Unhandled exception: {crash.ExceptionObject}");

        // What outlasts a run: the process, which the command line and the commands set, what the settings keep, the
        // native libraries, and the world as the last run saved it.
        using AppProcess process = new(time, Environment.Exit, log);
        using Terminal terminal = new(process, log);
        log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        FileSystem files = new();
        NativeLibraries natives = new();
        NativePlatform platform = new(
            RuntimeInformation.RuntimeIdentifier,
            OperatingSystem.IsWindows() ? ".dll"
                : OperatingSystem.IsMacOS() ? ".dylib"
                : ".so"
        );

        // With no run, no gem gives its types yet: Core's are enough for the project file.
        JsonDialect json = JsonDialect.CreateCore();
        KeptSettings settings = new(CanRestart);
        Result read = LaunchOptions.Read(commandLine, process, settings, files, json, RunProcess, log);
        if (!read.Ok)
        {
            log.Critical($"The command line was not run: {read.Error}");

            return 1;
        }

        // The runs, each all new: a typed command that asks for another project, or a restart that the user or the
        // owner asks for, ends the run, and the next run starts new.
        Task<Result<byte[]>>? restorePoint = null;
        while (true)
        {
            if (GetExitCode(process, log) is { } code)
                return code;

            Run.Play(
                process,
                settings,
                files,
                folders,
                natives,
                platform,
                terminal,
                assert,
                time,
                ref restorePoint,
                log
            );
        }
    }

    // The exit code of the process, or null while the process has a project to run. With no project, a job such as new
    // is done, or the project did not open.
    private static int? GetExitCode(AppProcess process, Log log)
    {
        if (log.HasFatalError)
        {
            log.Critical($"Exiting with code 2 due to logged errors. Error count: {log.ErrorCount}");

            return 2;
        }

        if (process.Project is null)
            return log.ErrorCount == 0 ? 0 : 1;

        return process.IsExiting ? 0 : null;
    }

    // Runs program until it ends, and gives its exit code, or why it did not start.
    private static Result<int> RunProcess(string program, IReadOnlyList<string> arguments)
    {
        try
        {
            using Process process = Process.Start(program, arguments);
            process.WaitForExit();

            return Result.Success(process.ExitCode);
        }
        catch (Win32Exception ex)
        {
            return Result.Failure(ex.Message);
        }
    }
}
