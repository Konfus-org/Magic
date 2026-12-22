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
    private Entity _owner;
    private World? _world;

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

    /// <summary>
    /// Where the entity was when it first started: where it is closed. A save keeps it, as the entity is anywhere on its
    /// slide then; null until the first start.
    /// </summary>
    [JsonInclude]
    private Vector3? Closed { get; set; }

    public void Start(Entity owner, World world, Services services)
    {
        _owner = owner;
        _world = world;
        Closed ??= world.Get<Transform>(owner).Position;
    }

    public void Update(in Frame frame)
    {
        // Start gives the world before the first update.
        if (_world is null)
            return;

        // Where in the cycle the world's time is: closed, sliding open, open, then sliding closed.
        float hold = MathF.Max(HoldSec, 0);
        float slide = MathF.Max(SlideSec, 0.01f);
        float t = (float)(frame.SimSec % (2 * (hold + slide)));
        float open =
            t < hold ? 0
            : t < hold + slide ? (t - hold) / slide
            : t < (2 * hold) + slide ? 1
            : 1 - ((t - (2 * hold) - slide) / slide);
        open = open * open * (3 - (2 * open));

        ref Transform transform = ref _world.Mutate<Transform>(_owner);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);
        transform.Position = Closed.GetValueOrDefault() + (right * (OpenMetres * open));
    }
}
