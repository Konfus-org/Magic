using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// The JSON-RPC link to the owner on the standard input and output: the handshake, the log, the CLI lines and the
/// stop.
/// </summary>
/// <remarks>
/// The messages come as the terminal's lines, which it reads for the whole process. Any thread writes, one message at
/// a time. When the input ends, as when the owner stops, Magic exits. What the handshake gave is on the
/// <see cref="AppOwner"/>, so the link of the run after a restart goes on from it.
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The owner's protocol is the process's own standard output."
)]
internal sealed class Link : Disposable, ILogSink
{
    // Lines logged before the owner is ready for them, which it gets then. The oldest go first past the limit.
    private const int EarlyLimit = 1000;

    private readonly App _app;
    private readonly ITerminal _terminal;
    private readonly Lock _writing = new();
    private readonly Queue<Log.Entry> _early = [];
    private readonly CancellationTokenSource _ending = new();
    private readonly Stream? _output;

    internal Link(App app, ITerminal terminal)
    {
        _app = app;
        _terminal = terminal;

        // It reads and writes only when an owner holds the input and the output.
        if (app.Owner is not { } owner)
            return;

        _output = Console.OpenStandardOutput();
        ReadAsync(owner, _ending.Token).FireAndForget();
    }

    public void Write(in Log.Entry line)
    {
        if (_app.Owner is not { } owner)
            return;

        // One lock for the test and the send, so that a line never passes the early lines.
        lock (_writing)
        {
            if (owner.IsReady)
            {
                SendLog(owner, line);

                return;
            }

            if (_early.Count == EarlyLimit)
                _early.Dequeue();
            _early.Enqueue(line);
        }
    }

    protected override void OnDispose()
    {
        _ending.Cancel();
        _ending.Dispose();
    }

    // The params of a message as a T, or null when it has none or they are no T.
    private static T? ReadParams<T>(Request message, JsonTypeInfo<T> contract)
        where T : class
    {
        try
        {
            return message.Params?.Deserialize(contract);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task ReadAsync(AppOwner owner, CancellationToken ending)
    {
        try
        {
            await foreach (string line in _terminal.OwnerMessages.ReadAllAsync(ending).ConfigureAwait(false))
            {
                if (line.Length > 0)
                    Answer(owner, line);
            }
        }
        catch (OperationCanceledException)
        {
            // The run ends, and the next run's link reads on.
            return;
        }

        // The owner stopped or closed the input: the protocol asks the engine to exit.
        _app.Exit();
    }

    private void Answer(AppOwner owner, string line)
    {
        Request? message;
        try
        {
            message = JsonSerializer.Deserialize(line, Contracts.Default.Request);
        }
        catch (JsonException ex)
        {
            Fail(null, -32700, $"The message is not JSON-RPC: {ex.Message}");

            return;
        }

        switch (message?.Method)
        {
            case "initialize":
                Initialize(owner, message);

                break;
            case "initialized":
                // The owner read the handshake: the lines logged meanwhile go to it, and the frames can start.
                lock (_writing)
                {
                    owner.IsReady = true;
                    while (_early.TryDequeue(out Log.Entry early))
                    {
                        SendLog(owner, early);
                    }
                }

                break;
            case "shutdown":
                owner.IsStopping = true;
                Send(new Reply<Done>(message.Id, new()), Contracts.Default.ReplyDone);

                break;
            case "console/run":
                if (ReadParams(message, Contracts.Default.RunParams)?.Line is not { } typed)
                {
                    Fail(message.Id, -32602, "console/run takes a line, as {\"line\":\"query gems\"}.");

                    break;
                }

                // The line runs as a typed line does. Its results come as log lines, as the terminal writes them.
                _terminal.Enter(typed);
                if (message.Id is not null)
                    Send(new Reply<Done>(message.Id, new()), Contracts.Default.ReplyDone);

                break;
            case "exit":
                // The owner stops an engine that takes more than 3 s, and the end of a run can wait longer for work
                // that cannot stop, such as a shader compile. A run's end saves nothing, so the process ends now.
                App.ExitNow(owner.Name);

                break;
            default:
                // An unknown notification is ignored, so a newer owner works with this engine.
                if (message?.Id is not null)
                    Fail(message.Id, -32601, $"The method {message.Method} is not known.");

                break;
        }
    }

    private void Initialize(AppOwner owner, Request message)
    {
        // The owner offers frames on a pipe when it wants them.
        InitializeParams? given = ReadParams(message, Contracts.Default.InitializeParams);
        bool takesPixels = false;
        if (given?.Frames is { Pipe: { } pipe, Transports: { } transports } && transports.Contains("pixels"))
        {
            owner.FramePipe = pipe;
            takesPixels = true;
        }

        string version = typeof(Link).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        InitializeResult result = new(
            1,
            new EngineInfo("Magic", version),
            new Capabilities(takesPixels ? new FrameCapability("pixels") : null)
        );
        Send(new Reply<InitializeResult>(message.Id, result), Contracts.Default.ReplyInitializeResult);
    }

    private void SendLog(AppOwner owner, in Log.Entry line)
    {
        if (owner.IsStopping)
            return;

        string level = line.Level switch
        {
            Log.Level.Verbose => "debug",
            Log.Level.Info => "info",
            Log.Level.Warn => "warning",
            Log.Level.Error or Log.Level.Critical => "error",
            _ => "info",
        };
        Send(
            new Notification<LogParams>("log", new LogParams(level, line.Message)),
            Contracts.Default.NotificationLogParams
        );
    }

    private void Fail(JsonElement? id, int code, string text) =>
        Send(new Failure(id, new RpcError(code, text)), Contracts.Default.Failure);

    // Writes one message, on one line, from one writer at a time.
    private void Send<T>(T message, JsonTypeInfo<T> contract)
    {
        if (_output is not { } output)
            return;

        lock (_writing)
        {
            try
            {
                JsonSerializer.Serialize(output, message, contract);
                output.WriteByte((byte)'\n');
                output.Flush();
            }
            catch (IOException)
            {
                // The owner closed the output as it stops. The end of the input ends the run.
            }
        }
    }
}
