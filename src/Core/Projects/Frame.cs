using Magic.Events;

namespace Magic.Projects;

/// <summary>
/// One frame's clocks and messages, given to each hook that the frame runs.
/// </summary>
public readonly record struct Frame
{
    public required uint Index { get; init; }

    /// <summary>
    /// Seconds since the run started.
    /// </summary>
    /// <remarks>
    /// It keeps counting while paused, for what still updates then.
    /// </remarks>
    public required double AppSec { get; init; }

    /// <summary>
    /// Seconds since the last frame.
    /// </summary>
    /// <remarks>
    /// It keeps counting while paused.
    /// </remarks>
    public required double AppDeltaSec { get; init; }

    /// <summary>
    /// Seconds the simulation has run.
    /// </summary>
    /// <remarks>
    /// It stops while paused.
    /// </remarks>
    public required double SimSec { get; init; }

    /// <summary>
    /// Seconds the simulation moved since the last frame, or the last fixed step in a fixed step.
    /// </summary>
    /// <remarks>
    /// It is zero while paused.
    /// </remarks>
    public required double SimDeltaSec { get; init; }

    /// <summary>
    /// The messages published during the last frame.
    /// </summary>
    /// <remarks>
    /// There are none in a fixed step: take them in an update hook.
    /// </remarks>
    public FrameEvents Events { get; init; }

    public bool IsPaused { get; init; }
}
