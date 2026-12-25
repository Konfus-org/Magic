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
    /// <summary>
    /// How fast the entity turns, in degrees a second.
    /// </summary>
    /// <remarks>
    /// A positive value turns as a left-handed rotation about <see cref="Axis"/> does.
    /// </remarks>
    public float DegreesPerSec { get; set; } = 6;

    /// <summary>
    /// What the entity turns about, in the space of its transform.
    /// </summary>
    /// <remarks>
    /// It does not need unit length.
    /// </remarks>
    public Vector3 Axis { get; set; } = Vector3.UnitY;

    public void Update(in Frame frame, Entity owner, World world)
    {
        // A paused world, or an axis of no length, leaves the entity unchanged, so its renderer uploads nothing.
        float length = Axis.Length();
        if (frame.SimDeltaSec <= 0 || length <= 0)
            return;

        float angle = DegreesPerSec * (float)frame.SimDeltaSec * MathF.PI / 180;
        ref Transform transform = ref world.Mutate<Transform>(owner);
        Quaternion turn = Quaternion.CreateFromAxisAngle(Axis / length, angle);
        transform.Rotation = Quaternion.Normalize(Quaternion.Concatenate(transform.Rotation, turn));
    }
}
