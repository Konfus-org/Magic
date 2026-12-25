using System.Numerics;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Slides its entity open along its own right axis and back again, over and over, in the time of the world: it holds
/// where it starts, closed, then slides open, holds open, and slides closed.
/// </summary>
public sealed class SlideCycle : IBehavior
{
    /// <summary>
    /// How far the entity slides to its own right to be open, in metres.
    /// </summary>
    public float OpenMetres { get; set; } = 3.2f;

    /// <summary>
    /// How long it stays closed, and then open, in seconds.
    /// </summary>
    public float HoldSec { get; set; } = 4;

    /// <summary>
    /// How long a slide takes, in seconds.
    /// </summary>
    public float SlideSec { get; set; } = 1.5f;

    // Where the entity is closed, which is where it first started; null until then. A save keeps it, as the entity is
    // anywhere on its slide then.
    [JsonInclude]
    private Vector3? Closed { get; set; }

    public void Start(Entity owner, World world, Services services) => Closed ??= world.Get<Transform>(owner).Position;

    public void Update(in Frame frame, Entity owner, World world)
    {
        // Where in the cycle the world's time is: closed, sliding open, open, then sliding closed.
        float holdSec = MathF.Max(HoldSec, 0);
        float slideSec = MathF.Max(SlideSec, 0.01f);
        float cycleSec = (float)(frame.SimSec % (2 * (holdSec + slideSec)));
        float open = cycleSec switch
        {
            _ when cycleSec < holdSec => 0,
            _ when cycleSec < holdSec + slideSec => (cycleSec - holdSec) / slideSec,
            _ when cycleSec < (2 * holdSec) + slideSec => 1,
            _ => 1 - ((cycleSec - (2 * holdSec) - slideSec) / slideSec),
        };
        open = open * open * (3 - (2 * open));

        ref Transform transform = ref world.Mutate<Transform>(owner);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);
        transform.Position = Closed.GetValueOrDefault() + (right * (OpenMetres * open));
    }
}
