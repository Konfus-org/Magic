using System.Numerics;
using Magic.Debugging;
using Magic.Media;
using Magic.Platform;

namespace Magic.Testing;

/// <summary>
/// A debug UI that keeps what it is told to show, and whose widgets answer as a user that does what the test says.
/// </summary>
/// <remarks>
/// What the test says before the widget is drawn, such as <see cref="Click"/>, happens one time, when it is drawn.
/// </remarks>
public sealed class FakeDebugUI : IDebugUI
{
    private readonly List<string> _lines = [];

    private readonly List<string> _notices = [];

    private readonly List<string> _windows = [];

    private readonly HashSet<string> _clicks = [];

    private readonly HashSet<string> _closed = [];

    private readonly Dictionary<string, string> _typed = [];

    /// <summary>
    /// Each line on screen that came, in order.
    /// </summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>
    /// Each notice that came, in order.
    /// </summary>
    public IReadOnlyList<string> Notices => _notices;

    /// <summary>
    /// The title of each window that was begun, in order.
    /// </summary>
    public IReadOnlyList<string> Windows => _windows;

    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Has the user click the button <paramref name="label"/>.
    /// </summary>
    public void Click(string label) => _clicks.Add(label);

    /// <summary>
    /// Has the user close the window <paramref name="title"/>.
    /// </summary>
    public void Close(string title) => _closed.Add(title);

    /// <summary>
    /// Has the user put <paramref name="text"/> into the field <paramref name="label"/>, without Enter.
    /// </summary>
    public void Type(string label, string text) => _typed[label] = text;

    public void DrawText(Vector3 position, string text, Color? color = null, string? tooltip = null) { }

    public void DrawText(string text, Color? color = null) => _lines.Add(text);

    public void DrawNotice(string text) => _notices.Add(text);

    public void BeginWindow(
        string title,
        ref bool isOpen,
        bool isScrollable = false,
        WindowPosition position = WindowPosition.TopRight
    )
    {
        _windows.Add(title);
        if (_closed.Remove(title))
            isOpen = false;
    }

    public void EndWindow() { }

    public void DrawLabel(string text) { }

    public bool DrawButton(string label) => _clicks.Remove(label);

    public bool DrawInput(string label, ref string text, string? hint = null, bool isFocused = false)
    {
        TakeTyped(label, ref text);

        return false;
    }

    public bool DrawTextArea(string label, ref string text, int lines, bool isFocused = false) =>
        TakeTyped(label, ref text);

    public bool DrawCheckbox(string label, ref bool value) => false;

    public bool DrawNumber(string label, ref float value) => false;

    public bool DrawChoice(string label, ref int index, ReadOnlySpan<string> options) => false;

    public bool DrawHeader(string label, bool isOpenAtStart = true, int depth = 0) => isOpenAtStart;

    public void BeginTable(string label, ReadOnlySpan<string> columns) { }

    public void DrawRow(ReadOnlySpan<string> cells) { }

    public void EndTable() { }

    public void DrawTooltip(string text) { }

    // Gives a field what the user typed into it, and says whether that changed it.
    private bool TakeTyped(string label, ref string text)
    {
        if (!_typed.Remove(label, out string? typed))
            return false;

        text = typed;

        return true;
    }
}
