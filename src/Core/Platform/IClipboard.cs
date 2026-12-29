namespace Magic.Platform;

/// <summary>
/// The OS clipboard, for copy and paste.
/// </summary>
/// <remarks>
/// A platform gem provides it. With no such gem, the text stays in the app. Use it only on the game thread.
/// </remarks>
public interface IClipboard
{
    /// <summary>
    /// The text on the clipboard, or empty if there is none.
    /// </summary>
    string Text { get; set; }
}

// For a run with no gem that provides the clipboard of the OS: copy and paste work in the app alone.
internal sealed class AppClipboard : IClipboard
{
    public string Text { get; set; } = string.Empty;
}
