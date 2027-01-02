namespace Magic.WorldStreaming;

/// <summary>
/// When the domains of the open realm load and unload.
/// </summary>
public sealed class StreamingSettings
{
    /// <summary>
    /// A domain loads when a camera is at most this many metres from its bounds, whichever way the camera looks.
    /// </summary>
    public float Distance { get; set; } = 256;

    /// <summary>
    /// A domain that a camera sees loads when the camera is at most this many metres from its bounds.
    /// </summary>
    /// <remarks>
    /// A camera with no far limit thus does not load each domain in front of it.
    /// </remarks>
    public float SeenDistance { get; set; } = 1024;

    /// <summary>
    /// A domain unloads when no camera was near it or saw it for this many seconds.
    /// </summary>
    /// <remarks>
    /// A player that turns around and back thus does not load the same domains again.
    /// </remarks>
    public float UnloadSec { get; set; } = 10;
}
