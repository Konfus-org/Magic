using Magic.Ecs;
using Magic.Media;

namespace Magic.Resources.Components;

/// <summary>
/// The ambiance of a place: the light that reaches each surface from all around, and the floor, which is the least
/// light.
/// </summary>
/// <remarks>
/// <para>
/// It holds in the entity's <see cref="Volume"/>. The one with no volume is the world's ambiance, which holds
/// everywhere, under each volume. A world with none has no ambient light and no floor. A <see cref="Share"/> of 0 gives
/// a fixed floor, which does not follow the world's light.
/// </para>
/// <para>
/// The ambient occlusion darkens the light and the floor. The floor is <see cref="Share"/> nits for each lux that the
/// world's light gives the ground, clamped from <see cref="Floor"/> to <see cref="Ceiling"/>. By day it follows the
/// sun, and at night the moon, so a night stays dark. A room that the sun lights only through its door and its windows
/// takes a small share. Where volumes overlap, each moves the values towards its own by its weight, in order of
/// <see cref="Volume.Priority"/>.
/// </para>
/// <para>
/// A room whose floor is a small share of the world's light, with a soft edge 10 cm deep:
/// <code>
/// [ { "id": 7018, "values": { "scale": { "x": 8, "y": 3, "z": 6 } } },
///   { "id": 7019, "values": { "blendDistance": 0.1 } },
///   { "id": 7001, "values": { "share": 0.001 } } ]
/// </code>
/// The ids are those of the transform, the volume and the ambiance.
/// </para>
/// </remarks>
public record struct Ambiance : IComponent
{
    /// <summary>
    /// The color of the light and of the floor.
    /// </summary>
    public Color Color = new(1, 1, 1);

    /// <summary>
    /// The light that reaches each surface from all around, in nits.
    /// </summary>
    public float Luminance;

    /// <summary>
    /// The nits of the floor for each lux that the world's light gives the ground.
    /// </summary>
    /// <remarks>
    /// A value of 0 gives a fixed floor.
    /// </remarks>
    public float Share;

    /// <summary>
    /// The least light of the floor, in nits.
    /// </summary>
    public float Floor;

    /// <summary>
    /// The most light of the floor, in nits.
    /// </summary>
    /// <remarks>
    /// With no value, the floor has no top. It is finite, so that the ceilings of two volumes blend.
    /// </remarks>
    public float Ceiling = float.MaxValue;

    public Ambiance() { }
}
