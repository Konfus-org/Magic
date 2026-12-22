using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Samples.ProjectName.Scripts;

/// <summary>
/// A script: an entity that has <c>Scripts/Turn.cs</c> turns about its up axis. A prefab sets its values beside the
/// handle of the script, and the console sets them while the game runs.
/// </summary>
public sealed class Turn : IBehavior
{
    private Entity _owner;
    private World? _world;

    /// <summary>
    /// Degrees a second.
    /// </summary>
    public float DegreesPerSec { get; set; } = 30;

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

        float angle = float.DegreesToRadians(DegreesPerSec * (float)frame.SimDeltaSec);
        ref Transform transform = ref _world.Mutate<Transform>(_owner);
        transform.Rotation = Quaternion.Normalize(
            Quaternion.Concatenate(transform.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle))
        );
    }
}
