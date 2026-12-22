using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Turns its entity in place at a steady rate, in the time of the world, so it stands still while the world is paused.
/// </summary>
public sealed class Spin : IBehavior
{
    private Entity _owner;
    private World? _world;

    /// <summary>
    /// Degrees a second. A positive value turns as a left-handed rotation about <see cref="Axis"/> does.
    /// </summary>
    public float DegreesPerSec { get; set; } = 6;

    /// <summary>
    /// What it turns about, in the space of its transform. It does not need unit length.
    /// </summary>
    public Vector3 Axis { get; set; } = Vector3.UnitY;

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

        // A paused world, or an axis of no length, leaves the entity unchanged, so its renderer uploads nothing.
        float length = Axis.Length();
        if (frame.SimDeltaSec <= 0 || length <= 0)
            return;

        float angle = DegreesPerSec * (float)frame.SimDeltaSec * MathF.PI / 180;
        ref Transform transform = ref _world.Mutate<Transform>(_owner);
        Quaternion turn = Quaternion.CreateFromAxisAngle(Axis / length, angle);
        transform.Rotation = Quaternion.Normalize(Quaternion.Concatenate(transform.Rotation, turn));
    }
}
