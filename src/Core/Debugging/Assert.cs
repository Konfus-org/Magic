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
/// <remarks>
/// The host makes one for the process, because the process ends one time. A part takes it in its constructor.
/// </remarks>
public sealed class Assert
{
    // The time at the start of the name of a crash file, so that the names sort by age.
    private const string TimeFormat = "yyyy-MM-dd_HH-mm-ss.fff";

    private readonly Folders _folders;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private int _crashing;

    internal Assert(Folders folders, TimeProvider time, Log log)
    {
        _folders = folders;
        _time = time;
        _log = log;
    }

    /// <summary>
    /// Crashes the run <see cref="Now"/> when <paramref name="condition"/> is false, a state that cannot be.
    /// </summary>
    /// <remarks>
    /// It is active in each build. The message is the condition's source, then <paramref name="message"/>.
    /// </remarks>
    public void True(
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
    public void False(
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
    /// Logs <paramref name="message"/> as <see cref="Log.Critical"/>, writes a crash file and ends the process.
    /// </summary>
    /// <remarks>
    /// No gem is disposed. The crash file is &lt;time&gt;.crash in <see cref="Folders.Crashes"/>, with the message, the
    /// calling stack and the id of the process, which finds the log of the run when a gem writes one. The terminal
    /// shows its path. If the file cannot be written, the same text goes to standard error. An attached debugger breaks
    /// first.
    /// </remarks>
    [DoesNotReturn]
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "A crash prints straight to the terminal, past sinks that may be what failed, and can come "
            + "before any file system exists."
    )]
    public void Now(
        string message = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        // Only the first crash writes; another thread crashing at the same time waits for the process to end.
        if (Interlocked.Exchange(ref _crashing, 1) == 1)
            Thread.Sleep(Timeout.Infinite);

        _log.Critical(message, member, file, line);

        // The stack skips Now, so it starts where the crash was called. The id of the process finds the log of
        // the run.
        StringBuilder text = new StringBuilder()
            .Append("Crash: ")
            .Append(message)
            .Append(" (")
            .Append(Path.GetFileName(file))
            .Append(':')
            .Append(line)
            .Append(" in ")
            .Append(member)
            .Append(")\n")
            .Append(new StackTrace(1, true).ToString())
            .Append("\nProcess: ")
            .Append(Environment.ProcessId)
            .Append('\n');

        string path = IFileSystem.Combine(
            _folders.Crashes,
            _time.GetLocalNow().ToString(TimeFormat, CultureInfo.InvariantCulture) + ".crash"
        );
        try
        {
            Directory.CreateDirectory(_folders.Crashes);
            File.WriteAllText(path, text.ToString().ReplaceLineEndings("\n"));

            // The log has already written the message to the terminal, so only the path follows.
            Console.Error.WriteLine($"Crash file: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The crash file {path} was not written: {ex.Message}");
            Console.Error.WriteLine(text);
        }

        // A developer debugging any build stops here, at the crash, before the process ends. With no debugger
        // attached nothing waits, so a run nobody watches still ends.
        if (Debugger.IsAttached)
            Debugger.Break();

        Environment.FailFast(message);
    }

    private static string FormatFailed(string expression, string message) =>
        message.Length == 0 ? $"Assert failed: {expression}" : $"Assert failed: {expression}: {message}";
}
