using System.Numerics;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Moves its entity along its own right axis and its own forward axis at steady rates, in the time of the world, so it
/// stands still while the world is paused.
/// </summary>
public sealed class Glide : IBehavior
{
    /// <summary>
    /// How fast the entity moves along its own right axis, in metres a second.
    /// </summary>
    /// <remarks>
    /// A negative value moves it to its left.
    /// </remarks>
    public float MetresPerSec { get; set; } = 1;

    /// <summary>
    /// How fast the entity moves along the way it faces, its own +Z axis, in metres a second.
    /// </summary>
    /// <remarks>
    /// A camera looks along the same axis. A negative value moves the entity back.
    /// </remarks>
    public float ForwardMetresPerSec { get; set; }

    /// <summary>
    /// Seconds of the world's time after which it stops, so that it ends where it was sent however late it is told
    /// to stop; 0 for never.
    /// </summary>
    public float Seconds { get; set; }

    // Seconds of the world's time that it has moved for.
    [JsonInclude]
    private double MovedSec { get; set; }

    public void Update(in Frame frame, Entity owner, World world)
    {
        // A paused world, no speed, or a glide that is over leaves the entity unchanged, so its renderer uploads
        // nothing.
        bool isOver = Seconds > 0 && MovedSec >= Seconds;
        if (frame.SimDeltaSec <= 0 || (MetresPerSec == 0 && ForwardMetresPerSec == 0) || isOver)
            return;

        double step = Seconds > 0 ? Math.Min(frame.SimDeltaSec, Seconds - MovedSec) : frame.SimDeltaSec;
        MovedSec += step;
        ref Transform transform = ref world.Mutate<Transform>(owner);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        transform.Position += ((right * MetresPerSec) + (forward * ForwardMetresPerSec)) * (float)step;
    }
}
