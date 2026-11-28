using System.ComponentModel;
using Magic.Configuration;

namespace Magic.Worlds;

/// <summary>
/// What the console sets and reads of the time of the world, under the path <c>World</c>.
/// </summary>
[Category("World")]
internal interface IWorldClock : IRuntimeState
{
    /// <summary>
    /// Whether the time of the world stands still, with no fixed steps, from the next frame.
    /// </summary>
    bool IsPaused { get; set; }

    /// <summary>
    /// How fast the time of the world runs against real time, from the next frame.
    /// </summary>
    float TimeScale { get; set; }
}
