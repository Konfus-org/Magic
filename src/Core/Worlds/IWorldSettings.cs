namespace Magic.Worlds;

/// <summary>
/// What the CLI sets and reads of the world, under the path <c>World</c>.
/// </summary>
internal interface IWorldSettings
{
    /// <summary>
    /// Whether the time of the world stands still, with no fixed steps, from the next frame.
    /// </summary>
    bool IsPaused { get; set; }

    /// <summary>
    /// How fast the time of the world runs against real time, from the next frame.
    /// </summary>
    float TimeScale { get; set; }

    /// <summary>
    /// The seconds that the gems get to settle what a load brought, before the world shows as it is.
    /// </summary>
    double SettleLimitSec { get; set; }

    /// <summary>
    /// The frames that the gems get to settle what a load brought, before the world shows as it is.
    /// </summary>
    int SettleLimitFrames { get; set; }
}
