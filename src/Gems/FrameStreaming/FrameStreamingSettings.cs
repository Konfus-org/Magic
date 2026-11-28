using System.ComponentModel;
using Magic.Configuration;

namespace Magic.FrameStreaming;

/// <summary>
/// How often the gem logs that it runs.
/// </summary>
[Category("FrameStreaming")]
public sealed class FrameStreamingSettings : ISettings
{
    /// <summary>
    /// The path of a render texture, for example <c>Materials/Screen.rtex</c>, or empty for the window. Magic reads it
    /// at the first frame.
    /// </summary>
    public string Target { get; set; } = string.Empty;
}
