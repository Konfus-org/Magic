using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.CLI;

/// <summary>
/// The terminal Magic runs in.
/// </summary>
/// <remarks>
/// Use it from any thread. Standard output holds only what a command gives back, such as the values of <c>query</c> or
/// a screenshot's path. The log, the status line and the prompt go to standard error, so a pipe never mixes the two.
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The one place that writes to the console and reads from it."
)]
internal sealed class Terminal : Disposable, ITerminal, IProgress<LoadProgress>, ILogSink
{
    private const string Prompt = "(∩^o^)⊃━☆ ";

    // A load that is part way shows that part of the bar.
    private const string FullBar = "✩₊˚.⋆☾⋆⁺₊✧✩₊˚.⋆☾⋆⁺₊✧";

    // Clears the line of the cursor, which a bar or the prompt can hold, and goes back to its start.
    private const string ClearLine = "\e[2K\r";

    // Guards what a person sees: the typed line, and the writes to standard error that draw it again.
    private readonly Lock _screen = new();

    // Drawn again after the prompt, below each line that is written meanwhile.
    private readonly StringBuilder _typing = new();

    // The lines for the CLI, and the owner's messages. The reader of the standard input gives its lines to the one
    // that the owner picks.
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new() { SingleReader = true });

    private readonly Channel<string> _ownerMessages = Channel.CreateUnbounded<string>(
        new() { SingleReader = true, SingleWriter = true }
    );

    private readonly AppProcess _process;

    private int _isReading;

    /// <summary>
    /// Shows the warnings and the errors of the log in the terminal until it is disposed.
    /// </summary>
    public Terminal(AppProcess process, Log log)
    {
        _process = process;

        // UTF-8 shows the stars, not question marks.
        Console.OutputEncoding = Encoding.UTF8;
        Track(log.Register(this));
    }

    /// <summary>
    /// Draws a command's progress as a bar of stars on the status line, each report over the last.
    /// </summary>
    public IProgress<LoadProgress> Progress => this;

    /// <summary>
    /// The lines for the CLI: those that a person typed or that were piped in, and those that <see cref="Enter"/>
    /// gave.
    /// </summary>
    /// <remarks>
    /// The first use starts the reader and greets a person.
    /// </remarks>
    public ChannelReader<string> Lines
    {
        get
        {
            StartReading();

            return _lines.Reader;
        }
    }

    /// <summary>
    /// The lines of the input while an owner holds it.
    /// </summary>
    /// <remarks>
    /// The first use starts the reader.
    /// </remarks>
    public ChannelReader<string> OwnerMessages
    {
        get
        {
            StartReading();

            return _ownerMessages.Reader;
        }
    }

    /// <summary>
    /// Writes <paramref name="line"/>, a command's result, to standard output, over any bar or prompt.
    /// </summary>
    /// <remarks>
    /// When a person is typing, the prompt and the typed line are drawn again below it.
    /// </remarks>
    public void WriteResult(string line)
    {
        // An owner holds the standard output, so the results go to standard error.
        if (_process.Owner is not null)
        {
            Console.Error.WriteLine(line);

            return;
        }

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

    /// <summary>
    /// Gives <paramref name="line"/> to <see cref="Lines"/>, as a typed line comes.
    /// </summary>
    public void Enter(string line) => _lines.Writer.TryWrite(line);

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

    private void StartReading()
    {
        if (Interlocked.Exchange(ref _isReading, 1) == 1)
            return;

        // The greeting goes over the last status that a load left.
        if (!Console.IsInputRedirected)
        {
            lock (_screen)
                Console.Error.Write($"{ClearLine}Welcome to the CLI, type 'help' for commands.\n{Prompt}");
        }

        ChannelWriter<string> lines = _process.Owner is not null ? _ownerMessages.Writer : _lines.Writer;
        Thread reader = new(() => ReadTyped(lines)) { IsBackground = true, Name = "CLI Reader" };
        reader.Start();
    }

    // It reads and echoes the keys of a person one by one, so that it can draw the typed line again.
    private void ReadTyped(ChannelWriter<string> lines)
    {
        if (Console.IsInputRedirected)
        {
            // Text piped in can start with a byte order mark.
            while (Console.ReadLine() is { } line)
            {
                lines.TryWrite(line.TrimStart('\uFEFF'));
            }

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

    private string GetPromptLine() =>
        Volatile.Read(ref _isReading) == 1 && !Console.IsInputRedirected ? $"{Prompt}{_typing}" : string.Empty;

    // Draws, for example: [✩₊˚.⋆☾⋆⁺₊✧        ] Loading Models 3 of 9. A step that has no count shows as its text alone.
    void IProgress<LoadProgress>.Report(LoadProgress value)
    {
        if (Console.IsErrorRedirected)
            return;

        string status = value.Work;
        if (value.Total > 0)
        {
            int width = FullBar.Length;
            int filled = Math.Clamp(width * value.Done / value.Total, 0, width);
            status = $"[{FullBar[..filled].PadRight(width)}] {value.Work} {value.Done} of {value.Total}";
        }

        // On the line of the cursor, over the last status.
        lock (_screen)
            Console.Error.Write($"{ClearLine}{status}");
    }

    // The terminal shows only the warnings and the errors: the log file holds each line.
    void ILogSink.Write(in Log.Entry line)
    {
        if (line.Level < Log.Level.Warn)
            return;

        string text = line.ToString();
        if (Console.IsErrorRedirected)
            Console.Error.WriteLine(text);
        else
        {
            lock (_screen)
                Console.Error.Write($"{ClearLine}{Colorize(line.Level, text)}\n{GetPromptLine()}");
        }
    }
}
