using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Makes the point light of its entity flicker like a flame: its intensity goes up and down around the intensity
/// that it starts with.
/// </summary>
public sealed class Flicker : IBehavior
{
    /// <summary>
    /// How far the intensity goes from where it started, as a share of it.
    /// </summary>
    public float Depth { get; set; } = 0.35f;

    /// <summary>
    /// The intensity that the light started with. A save keeps it, as the light's intensity then is a flicker away from
    /// it; null until the first start.
    /// </summary>
    [JsonInclude]
    private float? BaseIntensity { get; set; }

    public void Start(Entity owner, World world, Services services) =>
        BaseIntensity ??= world.Get<PointLight>(owner).Intensity;

    public void Update(in Frame frame, Entity owner, World world)
    {
        // Three sines at rates that do not line up, so the flicker never repeats in a way that shows.
        float t = (float)frame.SimSec;
        float wave = (MathF.Sin(t * 7.1f) + MathF.Sin(t * 13.3f) + MathF.Sin(t * 23.7f)) / 3;
        world.Mutate<PointLight>(owner).Intensity = BaseIntensity.GetValueOrDefault() * (1 + (Depth * wave));
    }
}
