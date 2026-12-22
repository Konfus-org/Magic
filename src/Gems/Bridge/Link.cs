using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// The JSON-RPC link to the owner on the standard input and output: the handshake, the log and the stop.
/// </summary>
/// <remarks>
/// A thread of its own reads the input, one message a line. Any thread writes, one message at a time. When the input
/// ends, as when the owner stops, Magic exits.
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The owner's protocol is the process's own standard input and output."
)]
internal sealed class Link(App app) : Disposable, ILogSink
{
    // Lines logged before the owner is ready for them, which it gets then. The oldest go first past the limit.
    private const int EarlyLimit = 1000;

    private readonly Lock _writing = new();
    private readonly Queue<Log.Entry> _early = [];
    private Stream? _output;

    // Set from the reader thread, read by the render thread.
    private volatile string? _pipe;
    private volatile bool _isReady;
    private volatile bool _isStopping;

    /// <summary>
    /// The name of the pipe that the owner reads frames from, while it wants them; else null.
    /// </summary>
    public string? Pipe => _isReady && !_isStopping ? _pipe : null;

    /// <summary>
    /// Starts to read the owner's messages, when an owner holds the input and the output.
    /// </summary>
    public void Start()
    {
        if (app.Owner is null)
            return;

        _output = Console.OpenStandardOutput();
        Thread reader = new(Read) { IsBackground = true, Name = "Bridge reader" };
        reader.Start();
    }

    public void Write(in Log.Entry line)
    {
        if (_output is null)
            return;

        lock (_writing)
        {
            if (!_isReady)
            {
                if (_early.Count == EarlyLimit)
                    _early.Dequeue();
                _early.Enqueue(line);

                return;
            }
        }

        SendLog(line);
    }

    private static void WriteResult(Utf8JsonWriter writer, JsonElement? id, Action<Utf8JsonWriter> result)
    {
        WriteId(writer, id);
        writer.WriteStartObject("result");
        result(writer);
        writer.WriteEndObject();
    }

    private static void WriteError(Utf8JsonWriter writer, JsonElement? id, int code, string text)
    {
        WriteId(writer, id);
        writer.WriteStartObject("error");
        writer.WriteNumber("code", code);
        writer.WriteString("message", text);
        writer.WriteEndObject();
    }

    private static void WriteId(Utf8JsonWriter writer, JsonElement? id)
    {
        writer.WritePropertyName("id");
        if (id is { } given)
            given.WriteTo(writer);
        else
            writer.WriteNullValue();
    }

    private void Read()
    {
        using StreamReader input = new(Console.OpenStandardInput(), new UTF8Encoding(false));
        while (input.ReadLine() is { } line)
        {
            if (line.Length > 0)
                Answer(line);
        }

        // The owner stopped or closed the input: the protocol asks the engine to exit.
        app.Exit();
    }

    private void Answer(string line)
    {
        JsonDocument message;
        try
        {
            message = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            Send(writer => WriteError(writer, null, -32700, $"The message is not JSON: {ex.Message}"));

            return;
        }

        using (message)
        {
            JsonElement root = message.RootElement;
            JsonElement? id = root.TryGetProperty("id", out JsonElement found) ? found.Clone() : null;
            string method = root.TryGetProperty("method", out JsonElement name) ? name.GetString() ?? "" : "";
            switch (method)
            {
                case "initialize":
                    Initialize(id, root.TryGetProperty("params", out JsonElement given) ? given : default);
                    break;
                case "initialized":
                    Ready();
                    break;
                case "shutdown":
                    _isStopping = true;
                    Send(writer => WriteResult(writer, id, static result => { }));
                    break;
                case "exit":
                    // The owner stops an engine that takes more than 3 s, and the end of a run can wait longer for
                    // work that cannot stop, such as a shader compile. A run's end saves nothing, so the process ends
                    // now, as exit --now does.
                    Log.Info($"Exiting immediately with code 0, as {app.Owner?.Name} asks.");
                    Environment.Exit(0);
                    break;
                default:
                    // An unknown notification is ignored, so a newer owner works with this engine.
                    if (id is not null)
                        Send(writer => WriteError(writer, id, -32601, $"The method {method} is not known."));
                    break;
            }
        }
    }

    private void Initialize(JsonElement? id, JsonElement given)
    {
        // The owner offers frames on a pipe when it wants them.
        bool offersPixels =
            given.ValueKind == JsonValueKind.Object
            && given.TryGetProperty("frames", out JsonElement frames)
            && frames.ValueKind == JsonValueKind.Object
            && frames.TryGetProperty("pipe", out JsonElement pipe)
            && pipe.ValueKind == JsonValueKind.String
            && frames.TryGetProperty("transports", out JsonElement transports)
            && transports.ValueKind == JsonValueKind.Array
            && transports.EnumerateArray().Any(transport => transport.ValueEquals("pixels"));
        if (offersPixels)
            _pipe = given.GetProperty("frames").GetProperty("pipe").GetString();

        string version = typeof(Link).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        Send(writer =>
            WriteResult(
                writer,
                id,
                result =>
                {
                    result.WriteNumber("protocolVersion", 1);
                    result.WriteStartObject("engine");
                    result.WriteString("name", "Magic");
                    result.WriteString("version", version);
                    result.WriteEndObject();
                    result.WriteStartObject("capabilities");
                    if (offersPixels)
                    {
                        result.WriteStartObject("frames");
                        result.WriteString("transport", "pixels");
                        result.WriteEndObject();
                    }

                    result.WriteEndObject();
                }
            )
        );
    }

    // The owner read the handshake: the lines logged meanwhile go to it, and the frames can start.
    private void Ready()
    {
        Log.Entry[] early;
        lock (_writing)
        {
            early = [.. _early];
            _early.Clear();
            _isReady = true;
        }

        foreach (Log.Entry line in early)
        {
            SendLog(line);
        }
    }

    private void SendLog(in Log.Entry line)
    {
        if (_isStopping)
            return;

        string level = line.Level switch
        {
            Log.Level.Verbose => "debug",
            Log.Level.Info => "info",
            Log.Level.Warn => "warning",
            Log.Level.Error or Log.Level.Critical => "error",
            _ => "info",
        };
        string text = line.Message;
        Send(writer =>
        {
            writer.WriteString("method", "log");
            writer.WriteStartObject("params");
            writer.WriteString("level", level);
            writer.WriteString("message", text);
            writer.WriteEndObject();
        });
    }

    // Writes one message, on one line, from one writer at a time.
    private void Send(Action<Utf8JsonWriter> write)
    {
        if (_output is not { } output)
            return;

        lock (_writing)
        {
            try
            {
                using (Utf8JsonWriter writer = new(output))
                {
                    writer.WriteStartObject();
                    writer.WriteString("jsonrpc", "2.0");
                    write(writer);
                    writer.WriteEndObject();
                }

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
