using System.Numerics;
using Magic.Media;
using Magic.Platform;

namespace Magic.Debugging;

/// <summary>
/// What a gem or script shows the developer while the game runs: text on screen and in the world, and windows with
/// buttons and fields.
/// </summary>
/// <remarks>
/// <para>
/// A UI gem provides it and decides how it looks.
/// </para>
/// <para>
/// <c>DrawText</c>, and what <see cref="Log"/> is told to show on screen, shows over the game and outside any window: a
/// few words at a place in the world, or a line on screen. Report it from any thread; it shows with the next frame
/// drawn.
/// </para>
/// <para>
/// The widgets, <see cref="BeginWindow"/> to <see cref="DrawTooltip"/>, draw windows in immediate mode: the calls in a
/// frame's Update are that frame's windows, so draw a window in each frame that it is open. Call them only on the game
/// thread, in Update of a gem made after the provider. A widget's label is drawn on its left, and the widget stretches
/// to the width of its window. The part of a label from <c>##</c> on is not shown, and tells apart widgets with the
/// same label. A widget answers from the input of the frame it is called in.
/// </para>
/// </remarks>
public interface IDebugUI
{
    /// <summary>
    /// Whether the debug UI shows.
    /// </summary>
    /// <remarks>
    /// While it is false, nothing of it draws and it takes no input, so skip building text. Windows are still drawn in
    /// Update while it is false, and their widgets answer as if nothing was clicked. Logging never depends on it.
    /// </remarks>
    bool IsEnabled { get; set; }

    /// <summary>
    /// Shows <paramref name="text"/> at <paramref name="position"/> in the world in the next frame drawn.
    /// </summary>
    /// <remarks>
    /// Call it in each frame that it shows. Write a few words; put detail in the log. <paramref name="tooltip"/> shows
    /// while the mouse rests on the text. A null <paramref name="color"/> is the UI's own.
    /// </remarks>
    void DrawText(Vector3 position, string text, Color? color = null, string? tooltip = null);

    /// <summary>
    /// Shows <paramref name="text"/> as a line on screen in the next frame drawn.
    /// </summary>
    /// <remarks>
    /// Call it in each frame that it shows. The line goes below the frame's earlier lines and above the lines that the
    /// log shows. It is not logged. A null <paramref name="color"/> is the UI's own.
    /// </remarks>
    void DrawText(string text, Color? color = null);

    /// <summary>
    /// Shows <paramref name="text"/> in a box in the middle of the screen in the next frame drawn.
    /// </summary>
    /// <remarks>
    /// Call it in each frame that it shows, in Update and outside a window. It is for a few words that the user waits
    /// on, such as "Please wait". It takes no input.
    /// </remarks>
    void DrawNotice(string text);

    /// <summary>
    /// Opens a movable window titled <paramref name="title"/> that holds what is drawn until <see cref="EndWindow"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its close button sets <paramref name="isOpen"/> to false.
    /// </para>
    /// <para>
    /// End a window before the next <see cref="BeginWindow"/>. After a click on the close button, stop drawing the
    /// window from the next frame, but still call this frame's <see cref="EndWindow"/>.
    /// </para>
    /// <para>
    /// With <paramref name="isScrollable"/>, the user sizes the window and it scrolls; otherwise it fits its contents.
    /// </para>
    /// <para>
    /// A window opens at <paramref name="position"/>. The user can then move it.
    /// </para>
    /// </remarks>
    void BeginWindow(
        string title,
        ref bool isOpen,
        bool isScrollable = false,
        WindowPosition position = WindowPosition.TopRight
    );

    void EndWindow();

    /// <summary>
    /// A line of text in the window.
    /// </summary>
    void DrawLabel(string text);

    /// <summary>
    /// True when clicked.
    /// </summary>
    bool DrawButton(string label);

    /// <summary>
    /// Draws a one-line text field that edits <paramref name="text"/>.
    /// </summary>
    /// <remarks>
    /// With <paramref name="isFocused"/>, it takes the keyboard when its window appears. Each field keeps the keyboard
    /// after Enter. <paramref name="hint"/> shows gray in the empty field, to say what a field with a hidden label
    /// takes.
    /// </remarks>
    /// <returns>True when Enter was pressed in it.</returns>
    bool DrawInput(string label, ref string text, string? hint = null, bool isFocused = false);

    /// <summary>
    /// Draws a text field of <paramref name="lines"/> lines that edits <paramref name="text"/>, where Enter starts a
    /// new line.
    /// </summary>
    /// <remarks>
    /// With <paramref name="isFocused"/>, it takes the keyboard when its window appears. A line wider than the field
    /// wraps. When the text has more lines than the field shows, a scrollbar appears. With <paramref name="lines"/> 0,
    /// the field fills the height that is left in its window, less one row for a button under it, and grows as the
    /// user sizes a scrollable window.
    /// </remarks>
    /// <returns>True when the value changed.</returns>
    bool DrawTextArea(string label, ref string text, int lines, bool isFocused = false);

    /// <summary>
    /// True when changed.
    /// </summary>
    bool DrawCheckbox(string label, ref bool value);

    /// <summary>
    /// Draws a number to drag left and right, or to type after a double-click.
    /// </summary>
    /// <returns>True when the value changed.</returns>
    bool DrawNumber(string label, ref float value);

    /// <summary>
    /// Draws a choice of one of <paramref name="options"/>, by index.
    /// </summary>
    /// <returns>True when the value changed.</returns>
    bool DrawChoice(string label, ref int index, ReadOnlySpan<string> options);

    /// <summary>
    /// Draws a header that folds away what is under it.
    /// </summary>
    /// <remarks>
    /// It starts open as <paramref name="isOpenAtStart"/> says, then toggles on a click. <paramref name="depth"/> nests
    /// it under the headers before it: it and what follows are indented one step for each, until the next header.
    /// </remarks>
    /// <returns>True while it is open: draw what is under it only then.</returns>
    bool DrawHeader(string label, bool isOpenAtStart = true, int depth = 0);

    /// <summary>
    /// Opens a table headed by <paramref name="columns"/>.
    /// </summary>
    /// <remarks>
    /// Draw rows with <see cref="DrawRow"/>, then call <see cref="EndTable"/>. Each column is as wide as its widest
    /// cell, and its edge drags to resize it. <paramref name="label"/> only tells the tables of one window apart.
    /// </remarks>
    void BeginTable(string label, ReadOnlySpan<string> columns);

    /// <summary>
    /// Draws a row of the open table, a cell per column in order.
    /// </summary>
    /// <remarks>
    /// Missing cells are empty. A <see cref="DrawTooltip"/> after it shows while the mouse rests anywhere on the row.
    /// </remarks>
    void DrawRow(ReadOnlySpan<string> cells);

    void EndTable();

    /// <summary>
    /// Shows <paramref name="text"/> while the mouse rests on what was drawn last.
    /// </summary>
    void DrawTooltip(string text);
}
