namespace Magic.Ecs.Components;

/// <summary>
/// A reflection probe: smooth surfaces near the entity's position reflect a cube of light that the renderer draws from
/// there, in place of the room light fill.
/// </summary>
/// <remarks>
/// <para>
/// Put the probe in the middle of a room, or near the reflective surfaces that need it. Its light reaches the surfaces
/// within <see cref="Radius"/> that it sees. A surface behind a wall, or out of the probe's sight, keeps the light behind
/// it. The probe gives specular light only: it does not light the surfaces round it.
/// </para>
/// <para>
/// A probe costs nothing while no view sees its radius. Where probes overlap, each gives its part, and what they leave
/// goes to the light behind them.
/// </para>
/// <para>
/// A probe in the middle of a room 8 m by 6 m, whose light reaches the far corners and fades over the last metre:
/// <code>
/// { "Transform": { "position": { "x": 0, "y": 1.85, "z": 0 } },
///   "Reflection": { "radius": 6, "blend": 1 } }
/// </code>
/// </para>
/// </remarks>
public record struct Reflection : IComponent
{
    /// <summary>
    /// The metres from the entity's position that the probe's light reaches.
    /// </summary>
    public float Radius = 5;

    /// <summary>
    /// The metres inside <see cref="Radius"/> over which the probe's light fades into the light behind it.
    /// </summary>
    public float Blend = 1;

    public Reflection() { }
}
