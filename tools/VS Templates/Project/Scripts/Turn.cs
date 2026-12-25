using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Samples.ProjectName.Scripts;

/// <summary>
/// A script: an entity that has <c>Scripts/Turn.cs</c> turns about its up axis.
/// </summary>
/// <remarks>
/// A prefab sets its values beside the handle of the script, and the console sets them while the game runs.
/// </remarks>
public sealed class Turn : IBehavior
{
    /// <summary>
    /// Degrees a second.
    /// </summary>
    public float DegreesPerSec { get; set; } = 30;

    public void Update(in Frame frame, Entity owner, World world)
    {
        float angle = float.DegreesToRadians(DegreesPerSec * (float)frame.SimDeltaSec);
        ref Transform transform = ref world.Mutate<Transform>(owner);
        transform.Rotation = Quaternion.Normalize(
            Quaternion.Concatenate(transform.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle))
        );
    }
}
