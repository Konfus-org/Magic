namespace Magic.Worlds;

// What the CLI sets and reads of the world, under the path World.
internal interface IWorldSettings
{
    // Whether the time of the world stands still, with no fixed steps, from the next frame.
    bool IsPaused { get; set; }

    // How fast the time of the world runs against real time, from the next frame.
    float TimeScale { get; set; }
}
