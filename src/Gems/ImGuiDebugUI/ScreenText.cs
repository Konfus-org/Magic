using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using Magic.Assets;
using Magic.Debugging;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// The text that shows over the game: what gems show at places in the world this frame, and the lines down the left of
/// the picture, which are what gems show this frame and then the lines logged to show on screen, each for its seconds.
/// </summary>
/// <remarks>
/// Any thread adds lines. The game thread takes what shows each frame. A logged line that comes again while it shows
/// stays up for its seconds from then; information counts how often it came, and a warning or an error shows between
/// <c>!!!</c>s.
/// </remarks>
public sealed class ScreenText : ILogSink
{
    // Linear, as Color is: white, an orange warning and a red error.
    internal static readonly Color White = new(1, 1, 1);

    internal static readonly Color Error = new(1, 0, 0);

    /// <summary>
    /// Seconds a logged line stays when its log call gives none.
    /// </summary>
    private const double LineSec = 5;

    private static readonly Color _warning = new(1, 0.376f, 0);

    private readonly ConcurrentQueue<TextLine> _thisFrame = new();

    private readonly ConcurrentQueue<WorldText> _inWorldThisFrame = new();

    private readonly ConcurrentQueue<Log.Entry> _logged = new();

    /// <summary>
    /// The logged lines that show, in the order they first came. Game thread.
    /// </summary>
    private readonly List<LoggedLine> _shown = [];

    internal ScreenText() { }

    public void Write(in Log.Entry line)
    {
        if (line.IsOnScreen)
            _logged.Enqueue(line);
    }

    /// <summary>
    /// Shows <paramref name="text"/> in the next frame that is drawn. Any thread.
    /// </summary>
    internal void Add(string text, Color color) => _thisFrame.Enqueue(new TextLine(text, color));

    /// <summary>
    /// Shows <paramref name="text"/> at <paramref name="position"/> in the world in the next frame that is drawn. Any
    /// thread.
    /// </summary>
    internal void Add(Vector3 position, string text, Color color, string? tooltip) =>
        _inWorldThisFrame.Enqueue(new WorldText(position, text, color, tooltip));

    /// <summary>
    /// Adds the text that shows at <paramref name="nowSec"/>: this frame's text in the world to
    /// <paramref name="inWorld"/>, and to <paramref name="lines"/> this frame's lines, then the logged ones. A logged
    /// line whose time is up goes. Game thread.
    /// </summary>
    internal void Take(double nowSec, List<WorldText> inWorld, List<TextLine> lines)
    {
        while (_inWorldThisFrame.TryDequeue(out WorldText text))
            inWorld.Add(text);

        while (_thisFrame.TryDequeue(out TextLine line))
            lines.Add(line);

        // A line that comes again counts, and its text is made again only then.
        while (_logged.TryDequeue(out Log.Entry line))
        {
            double expiresSec = nowSec + (line.ShowForSec ?? LineSec);
            int index = IndexOf(line.Message);
            int count = index < 0 ? 1 : _shown[index].Count + 1;
            LoggedLine shown = new(line.Message, ToTextLine(line.Message, line.Level, count), count, expiresSec);
            if (index < 0)
                _shown.Add(shown);
            else
                _shown[index] = shown;
        }

        // From the end, so a line whose time is up can go in the loop.
        for (int i = _shown.Count - 1; i >= 0; i--)
        {
            if (nowSec > _shown[i].ExpiresSec)
                _shown.RemoveAt(i);
        }

        foreach (LoggedLine shown in _shown)
            lines.Add(shown.Line);
    }

    /// <summary>
    /// A logged line as it shows: a warning or an error between <c>!!!</c>s in its colour, and information with how
    /// often it came.
    /// </summary>
    private static TextLine ToTextLine(string message, Log.Level level, int count)
    {
        if (level >= Log.Level.Warn)
            return new TextLine($"!!! {message} !!!", level == Log.Level.Warn ? _warning : Error);

        return count > 1
            ? new TextLine(string.Create(CultureInfo.InvariantCulture, $"{message} (x{count})"), White)
            : new TextLine(message, White);
    }

    /// <summary>
    /// The place of the shown line with <paramref name="message"/>, or -1.
    /// </summary>
    private int IndexOf(string message)
    {
        for (int i = 0; i < _shown.Count; i++)
        {
            if (_shown[i].Message == message)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// A logged line that shows, with its text as it shows, made when it came.
    /// </summary>
    private readonly record struct LoggedLine(string Message, TextLine Line, int Count, double ExpiresSec);
}

/// <summary>
/// A line of text on screen, in its colour.
/// </summary>
internal readonly record struct TextLine(string Text, Color Color);

/// <summary>
/// A few words at a place in the world, in their colour, with what shows while the mouse rests on them.
/// </summary>
internal readonly record struct WorldText(Vector3 Position, string Text, Color Color, string? Tooltip);
