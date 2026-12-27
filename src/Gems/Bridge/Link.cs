using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.CLI;
using Magic.Debugging;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// The JSON-RPC link to the owner on the standard input and output: the handshake, the log, the CLI lines and the
/// stop.
/// </summary>
/// <remarks>
/// The messages come as the terminal's lines, which it reads for the whole process. When the input ends, as when the
/// owner stops, Magic exits. What the handshake gave is on the <see cref="AppOwner"/>, so the link of the run after a
/// restart goes on from it.
/// </remarks>
internal sealed class Link : Disposable, ILogSink
{
    private readonly App _app;
    private readonly ITerminal _terminal;
    private readonly Log _log;
    private readonly CancellationTokenSource _stop = new();

    // Set when the owner's messages are no longer read, and the last one that was read has its answer.
    private readonly ManualResetEventSlim _answered = new(initialState: true);

    // It reads and writes only when an owner holds the input and the output.
    private readonly OwnerOutput? _output;

    /// <summary>
    /// Starts to read the messages of the owner, when there is one, and to write to the output that
    /// <paramref name="openOutput"/> gives.
    /// </summary>
    /// <remarks>
    /// The rest is for the <see cref="OwnerOutput"/> that it makes.
    /// </remarks>
    internal Link(
        App app,
        ITerminal terminal,
        Func<Stream> openOutput,
        TextWriter errors,
        Func<Action, Subscription> registerExit,
        TimeSpan exitLimit,
        Log log
    )
    {
        _app = app;
        _terminal = terminal;
        _log = log;

        if (app.Owner is not { } owner)
            return;

        _output = new OwnerOutput(owner, openOutput(), errors, registerExit, exitLimit, log);
        _answered.Reset();
        ReadAsync(owner, _output, _stop.Token).FireAndForget(_log);
    }

    public void Write(in Log.Entry line) => _output?.Write(line);

    protected override void OnDispose()
    {
        // A wait at a boundary: the answer to a message that was read still goes to the owner, and the next run's link
        // reads the messages after it. The game and the render thread have ended.
        _stop.Cancel();
        _answered.Wait();
        _output?.Dispose();
        _answered.Dispose();
        _stop.Dispose();
    }

    private static void Fail(OwnerOutput output, JsonElement? id, int code, string text) =>
        output.Send(new Failure(id, new RpcError(code, text)), JsonTypes.Default.Failure);

    // The params of a message as a T, or null when it has none or they are no T.
    private T? ReadParams<T>(Request message, JsonTypeInfo<T> jsonType)
        where T : class
    {
        try
        {
            return message.Params?.Deserialize(jsonType);
        }
        catch (JsonException ex)
        {
            _log.Warn($"The params of the owner's message {message.Method} were not read: {ex.Message}");

            return null;
        }
    }

    private void Initialize(AppOwner owner, OwnerOutput output, Request message)
    {
        // The owner offers frames on a pipe when it wants them.
        InitializeParams? given = ReadParams(message, JsonTypes.Default.InitializeParams);
        bool takesPixels = false;
        if (given?.Frames is { Pipe: { } pipe, Transports: { } transports } && transports.Contains("pixels"))
        {
            owner.FramePipe = pipe;
            takesPixels = true;
        }

        InitializeResult result = new(
            1,
            new EngineInfo("Magic", BuildInfo.Version),
            new Capabilities(takesPixels ? new FrameCapability("pixels") : null)
        );
        output.Send(new Reply<InitializeResult>(message.Id, result), JsonTypes.Default.ReplyInitializeResult);
    }

    private async Task ReadAsync(AppOwner owner, OwnerOutput output, CancellationToken cancel)
    {
        try
        {
            // When the run ends, the cancellation leaves this method here, and the next run's link reads on.
            await foreach (string line in _terminal.OwnerMessages.ReadAllAsync(cancel).ConfigureAwait(false))
            {
                if (line.Length > 0)
                    Answer(owner, output, line);
            }

            // The owner stopped or closed the input: the protocol asks the engine to exit.
            _app.Exit();
        }
        finally
        {
            _answered.Set();
        }
    }

    private void Answer(AppOwner owner, OwnerOutput output, string line)
    {
        Request? message;
        try
        {
            message = JsonSerializer.Deserialize(line, JsonTypes.Default.Request);
        }
        catch (JsonException ex)
        {
            Fail(output, null, -32700, $"The message is not JSON-RPC: {ex.Message}");

            return;
        }

        switch (message?.Method)
        {
            case "initialize":
                Initialize(owner, output, message);

                break;
            case "initialized":
                // The owner read the handshake: the lines logged meanwhile go to it, and the frames can start.
                output.StartLog();

                break;
            case "shutdown":
                output.EndLog();
                output.Send(new Reply<Done>(message.Id, new()), JsonTypes.Default.ReplyDone);

                break;
            case "console/run":
                if (ReadParams(message, JsonTypes.Default.RunParams)?.Line is not { } typed)
                {
                    Fail(output, message.Id, -32602, "console/run takes a line, as {\"line\":\"query gems\"}.");

                    break;
                }

                // The line runs as a typed line does. Its results come as log lines, as the terminal writes them.
                _terminal.Enter(typed);
                if (message.Id is not null)
                    output.Send(new Reply<Done>(message.Id, new()), JsonTypes.Default.ReplyDone);

                break;
            case "exit":
                // The owner stops an engine that takes more than 3 s, and the end of a run can wait longer for work
                // that cannot stop, such as a shader compile. A run's end saves nothing, so the process ends now.
                _app.ExitNow(owner.Name);

                break;
            default:
                // An unknown notification is ignored, so a newer owner works with this engine.
                if (message?.Id is not null)
                    Fail(output, message.Id, -32601, $"The method {message.Method} is not known.");

                break;
        }
    }
}
