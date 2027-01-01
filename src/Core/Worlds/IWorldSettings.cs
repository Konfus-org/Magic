namespace Magic.Worlds;

// What the CLI sets and reads of the world, under the path World.
internal interface IWorldSettings
{
    // Whether the time of the world stands still, with no fixed steps, from the next frame.
    bool IsPaused { get; set; }

    // How fast the time of the world runs against real time, from the next frame.
    float TimeScale { get; set; }

    // The seconds that the gems get to settle what a load brought, before the world shows as it is.
    double SettleLimitSec { get; set; }

    // The frames that the gems get to settle what a load brought, before the world shows as it is.
    int SettleLimitFrames { get; set; }
}
