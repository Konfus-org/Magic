using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading.Channels;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// The terminal Magic runs in. Any thread.
/// </summary>
/// <remarks>
/// Standard output holds only what a command gives back, such as the values of <c>query</c> or a screenshot's path. The
/// log, the progress bars and the prompt go to standard error, so a pipe never mixes the two.
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The one place that writes to the console and reads from it."
)]
// TODO(Konfus): Make the terminal less hacky, we need proper hooks for loading and such. Not a new method per thing,
// the terminal should be fairly self contained. When attached to VS it should route to the VS terminal.
public static class Terminal
{
    private const string Prompt = "(∩^o^)⊃━☆ ";

    // A load that is part way shows that part of the bar.
    private const string FullBar = "✩₊˚.⋆☾⋆⁺₊✧✩₊˚.⋆☾⋆⁺₊✧";

    // Clears the line of the cursor, which a bar or the prompt can hold, and goes back to its start.
    private const string ClearLine = "\e[2K\r";

    // Guards what a person sees: the typed line, and the writes to standard error that draw it again.
    private static readonly Lock _screen = new();

    // Drawn again after the prompt, below each line that is written meanwhile.
    private static readonly StringBuilder _typing = new();

    private static readonly Lazy<ChannelReader<string>> _typed = new(StartReading);

    // UTF-8 shows the stars, not question marks. A static constructor runs before the first line is written.
    static Terminal() => Console.OutputEncoding = Encoding.UTF8;

    /// <summary>
    /// Draws a load's progress as a bar of stars on standard error, each report over the last. Nothing when standard
    /// error is piped.
    /// </summary>
    public static IProgress<LoadProgress> Progress { get; } = new Bar();

    // The first use starts the reader and greets a person. A process that never reads, such as a test, does neither.
    internal static ChannelReader<string> Typed => _typed.Value;

    /// <summary>
    /// Draws the state of a world load where a bar is left now, on standard error. Nothing when it is piped.
    /// </summary>
    public static void WriteLoading(string what, string step)
    {
        if (Console.IsErrorRedirected)
            return;

        lock (_screen)
            Console.Error.Write($"{ClearLine}{what} {step}");
    }

    /// <summary>
    /// Writes <paramref name="line"/>, a command's result, to standard output, over any bar or prompt.
    /// </summary>
    /// <remarks>
    /// When a person is typing, the prompt and the typed line are drawn again below it.
    /// </remarks>
    public static void WriteResult(string line)
    {
        if (Console.IsErrorRedirected)
        {
            Console.Out.WriteLine(line);

            return;
        }

        lock (_screen)
        {
            Console.Error.Write(ClearLine);
            Console.Out.WriteLine(line);
            Console.Error.Write(GetPromptLine());
        }
    }

    internal static void WriteLog(in Log.Entry line)
    {
        if (line.Level < Log.Level.Warn)
            return;

        string text = line.ToString();
        if (Console.IsErrorRedirected)
        {
            Console.Error.WriteLine(text);

            return;
        }

        lock (_screen)
            Console.Error.Write($"{ClearLine}{Colorize(line.Level, text)}\n{GetPromptLine()}");
    }

    private static ChannelReader<string> StartReading()
    {
        if (!Console.IsInputRedirected)
        {
            lock (_screen)
                Console.Error.Write($"{ClearLine}Welcome to the magic CLI, type 'help' for commands.\n{Prompt}");
        }

        Channel<string> lines = Channel.CreateUnbounded<string>(new() { SingleReader = true, SingleWriter = true });
        Thread reader = new(() => ReadTyped(lines.Writer)) { IsBackground = true, Name = "CLI Reader" };
        reader.Start();

        return lines.Reader;
    }

    // It reads and echoes the keys of a person one by one, so that it can draw the typed line again.
    private static void ReadTyped(ChannelWriter<string> lines)
    {
        if (Console.IsInputRedirected)
        {
            // Text piped in can start with a byte order mark.
            while (Console.ReadLine() is { } line)
                lines.TryWrite(line.TrimStart('\uFEFF'));
            lines.Complete();

            return;
        }

        // A keyboard never ends: the thread is a background thread, so it ends with the process.
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            lock (_screen)
            {
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.Error.Write("\n" + Prompt);
                    lines.TryWrite(_typing.ToString());
                    _typing.Clear();
                }
                else if (key.Key == ConsoleKey.Backspace && _typing.Length > 0)
                {
                    _typing.Length--;
                    Console.Error.Write("\b \b");
                }
                else if (key.KeyChar >= ' ')
                {
                    _typing.Append(key.KeyChar);
                    Console.Error.Write(key.KeyChar);
                }
            }
        }
    }

    private static string GetPromptLine() =>
        _typed.IsValueCreated && !Console.IsInputRedirected ? $"{Prompt}{_typing}" : string.Empty;

    private static string Colorize(Log.Level level, string text) =>
        level switch
        {
            Log.Level.Verbose => $"\e[90m{text}\e[0m", // gray
            Log.Level.Info => text,
            Log.Level.Warn => $"\e[33m{text}\e[0m", // yellow
            Log.Level.Error => $"\e[31m{text}\e[0m", // red
            Log.Level.Critical => $"\e[1;97;41m{text}\e[0m", // bold white on red
            _ => text,
        };

    // Draws, for example: [✩₊˚.⋆☾⋆⁺₊✧        ] Loading Models 3 of 9
    private sealed class Bar : IProgress<LoadProgress>
    {
        public void Report(LoadProgress value)
        {
            if (Console.IsErrorRedirected)
                return;

            int width = FullBar.Length;
            int filled = value.Total == 0 ? width : Math.Clamp(width * value.Done / value.Total, 0, width);
            lock (_screen)
            {
                Console.Error.Write(
                    $"{ClearLine}[{FullBar[..filled].PadRight(width)}] {value.Work} {value.Done} of {value.Total}"
                );
            }
        }
    }
}
