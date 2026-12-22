using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Magic.Files;

namespace Magic.Debugging;

/// <summary>
/// Ends the process at once, from any thread, leaving a crash file and the OS's crash report.
/// </summary>
public static class Assert
{
    // The time at the start of the name of a crash file, so that the names sort by age.
    private const string TimeFormat = "yyyy-MM-dd_HH-mm-ss.fff";

    private static int _crashing;

    /// <summary>
    /// Crashes the run <see cref="Now"/> when <paramref name="condition"/> is false, a state that cannot be. Active in
    /// each build.
    /// </summary>
    /// <remarks>
    /// The message is the condition's source, then <paramref name="message"/>.
    /// </remarks>
    public static void True(
        [DoesNotReturnIf(false)] bool condition,
        string message = "",
        [CallerArgumentExpression(nameof(condition))] string expression = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        if (!condition)
            Now(FormatFailed(expression, message), member, file, line);
    }

    /// <summary>
    /// Crashes the run <see cref="Now"/> when <paramref name="condition"/> is true, a state that cannot be.
    /// </summary>
    public static void False(
        [DoesNotReturnIf(true)] bool condition,
        string message = "",
        [CallerArgumentExpression(nameof(condition))] string expression = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        if (condition)
            Now(FormatFailed(expression, message), member, file, line);
    }

    /// <summary>
    /// Logs <paramref name="message"/> as <see cref="Log.Critical"/>, writes a crash file and ends the process. No gem
    /// is disposed.
    /// </summary>
    /// <remarks>
    /// The crash file is &lt;time&gt;.crash in <see cref="Folders.Logs"/>, with the message, the calling stack and the
    /// path of the log file, which holds the lines logged before when a gem writes it. The terminal shows its path. If
    /// the file cannot be written, the same text goes to standard error. An attached debugger breaks first.
    /// </remarks>
    [DoesNotReturn]
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "A crash prints straight to the terminal, past sinks that may be what failed, and can come "
            + "before any file system exists."
    )]
    public static void Now(
        string message = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        // Only the first crash writes; another thread crashing at the same time waits for the process to end.
        if (Interlocked.Exchange(ref _crashing, 1) == 1)
            Thread.Sleep(Timeout.Infinite);

        Log.Critical(message, member, file, line);

        // Skips Now, so the stack starts where the crash was called.
        StringBuilder text = new();
        text.Append("Crash: ")
            .Append(message)
            .Append(" (")
            .Append(Path.GetFileName(file))
            .Append(':')
            .Append(line)
            .Append(" in ")
            .Append(member)
            .Append(")\n")
            .Append(new StackTrace(1, true).ToString());

        if (File.Exists(Folders.LogFile))
            text.Append("\nLog: ").Append(Folders.LogFile).Append('\n');

        // Log.Critical has already written the message to the terminal.
        WriteCrashFile(text.ToString());

        Crash(message);
    }

    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "A crash prints straight to the terminal, past sinks that may be what failed, and can come "
            + "before any file system exists."
    )]
    private static void WriteCrashFile(string text)
    {
        string path = Path.Join(
            Folders.Logs,
            DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture) + ".crash"
        );
        try
        {
            Directory.CreateDirectory(Folders.Logs);
            File.WriteAllText(path, text.ReplaceLineEndings("\n"));
            Console.Error.WriteLine($"Crash file: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The crash file {path} could not be written: {ex.Message}");
            Console.Error.WriteLine(text);
        }
    }

    // A developer debugging any build stops here, at the crash, before the process ends. With no debugger attached
    // nothing waits, so a run nobody watches still ends.
    [DoesNotReturn]
    private static void Crash(string message)
    {
        if (Debugger.IsAttached)
            Debugger.Break();

        Environment.FailFast(message);
    }

    private static string FormatFailed(string expression, string message) =>
        message.Length == 0 ? $"Assert failed: {expression}" : $"Assert failed: {expression}: {message}";
}
