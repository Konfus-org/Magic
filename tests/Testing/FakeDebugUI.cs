using System.Numerics;
using Magic.Debugging;
using Magic.Media;
using Magic.Platform;

namespace Magic.Testing;

/// <summary>
/// A debug UI that keeps each line it is told to show, and whose widgets answer that nothing was clicked.
/// </summary>
public sealed class FakeDebugUI : IDebugUI
{
    private readonly List<string> _lines = [];

    /// <summary>
    /// Each line on screen that came, in order.
    /// </summary>
    public IReadOnlyList<string> Lines => _lines;

    public bool IsEnabled { get; set; } = true;

    public void DrawText(Vector3 position, string text, Color? color = null, string? tooltip = null) { }

    public void DrawText(string text, Color? color = null) => _lines.Add(text);

    public void DrawNotice(string text) { }

    public void BeginWindow(
        string title,
        ref bool isOpen,
        bool isScrollable = false,
        WindowPosition position = WindowPosition.TopRight
    ) { }

    public void EndWindow() { }

    public void DrawLabel(string text) { }

    public bool DrawButton(string label) => false;

    public bool DrawInput(string label, ref string text, string? hint = null, bool isFocused = false) => false;

    public bool DrawTextArea(string label, ref string text, int lines, bool isFocused = false) => false;

    public bool DrawCheckbox(string label, ref bool value) => false;

    public bool DrawNumber(string label, ref float value) => false;

    public bool DrawChoice(string label, ref int index, ReadOnlySpan<string> options) => false;

    public bool DrawHeader(string label, bool isOpenAtStart = true, int depth = 0) => isOpenAtStart;

    public void BeginTable(string label, ReadOnlySpan<string> columns) { }

    public void DrawRow(ReadOnlySpan<string> cells) { }

    public void EndTable() { }

    public void DrawTooltip(string text) { }
}
