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
    private Entity _owner;
    private World? _world;

    /// <summary>
    /// Metres a second. A positive value moves the entity to its own right.
    /// </summary>
    public float MetresPerSec { get; set; } = 1;

    /// <summary>
    /// Metres a second along the way the entity faces, its own +Z axis, as a camera looks. A positive value moves
    /// it forward.
    /// </summary>
    public float ForwardMetresPerSec { get; set; }

    /// <summary>
    /// Seconds of the world's time after which it stops, so that it ends where it was sent however late it is told
    /// to stop; 0 for never.
    /// </summary>
    public float Seconds { get; set; }

    /// <summary>
    /// Seconds of the world's time that it has moved for.
    /// </summary>
    [JsonInclude]
    private double MovedSec { get; set; }

    public void Start(Entity owner, World world, Services services)
    {
        _owner = owner;
        _world = world;
    }

    public void Update(in Frame frame)
    {
        // Start gives the world before the first update.
        if (_world is null)
            return;

        // A paused world, no speed, or a glide that is over leaves the entity unchanged, so its renderer uploads
        // nothing.
        bool isOver = Seconds > 0 && MovedSec >= Seconds;
        if (frame.SimDeltaSec <= 0 || (MetresPerSec == 0 && ForwardMetresPerSec == 0) || isOver)
            return;

        double step = Seconds > 0 ? Math.Min(frame.SimDeltaSec, Seconds - MovedSec) : frame.SimDeltaSec;
        MovedSec += step;
        ref Transform transform = ref _world.Mutate<Transform>(_owner);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        transform.Position += ((right * MetresPerSec) + (forward * ForwardMetresPerSec)) * (float)step;
    }
}
