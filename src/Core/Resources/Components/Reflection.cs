using System.Numerics;
using Magic.Ecs;

namespace Magic.Resources.Components;

/// <summary>
/// A reflection probe: the surfaces inside the probe's box reflect a cube of light that the renderer draws from the
/// entity's position, in place of the room light fill.
/// </summary>
/// <remarks>
/// <para>
/// The probe lights each surface inside a box round the entity's position, turned as the entity is: Bevy's
/// <c>LightProbe</c> (crates/bevy_light/src/probe.rs, v0.20.1, MIT or Apache-2.0, used under MIT,
/// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_light/src/probe.rs), whose cube of 1 by 1 by 1 the
/// entity's transform scales. Here the box has its <see cref="Size"/> in metres. Make the box a little
/// larger than the room, so that it holds the surfaces of the walls, the floor and the ceiling. Let it end inside the
/// walls: a surface on the far side of a wall that is inside the box takes the probe's light too. The probe gives
/// specular light only: it does not light the surfaces round it.
/// </para>
/// <para>
/// A reflection shows the cube as if it lay on the faces of a box: the parallax-corrected cubemap of Bevy's
/// <c>ParallaxCorrection</c> (the same file). Give that box the size of the room in <see cref="ReflectedSize"/>, so
/// that a smooth surface shows the walls, the floor and the ceiling in their place. A thing that stands inside the
/// room is less exactly in its place.
/// </para>
/// <para>
/// A probe costs nothing while no view sees its box. Where probes overlap, each gives its part, and what they leave
/// goes to the light behind them.
/// </para>
/// <para>
/// A probe in the middle of a room 8 m by 6 m and 2.8 m high with walls 0.3 m thick. Its box ends in the middle of
/// the walls, and its light fades over the outer 0.15 m of the box, which is 0.15 over the size along each axis:
/// <code>
/// [ { "id": 7018, "values": { "position": { "x": 0, "y": 1.85, "z": 0 } } },
///   { "id": 7010, "values": { "size": { "x": 8.3, "y": 3.1, "z": 6.3 },
///                             "falloff": { "x": 0.018, "y": 0.048, "z": 0.024 },
///                             "reflectedSize": { "x": 8, "y": 2.8, "z": 6 } } } ]
/// </code>
/// The ids are those of the transform and the reflection.
/// </para>
/// </remarks>
public record struct Reflection : IComponent
{
    /// <summary>
    /// The metres of the box that the probe lights, along each axis of the entity, with the entity's position in its
    /// middle.
    /// </summary>
    public Vector3 Size = new(10);

    /// <summary>
    /// The part of <see cref="Size"/>, along each axis, over which the probe's light fades to none at each face: Bevy's
    /// <c>LightProbe::falloff</c>.
    /// </summary>
    /// <remarks>
    /// 0 is a sharp end at the faces. With 0.25, the light is whole in the inner half of the box and fades over the
    /// outer quarter of the size at each face. With 0.5, the light fades from the middle of the box to its faces, and
    /// above 0.5 it is not whole in the middle. This is what Bevy's shader does (<c>light_probe_iterator_next</c> of
    /// crates/bevy_pbr/src/light_probe.wesl, v0.20.1,
    /// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/light_probe.wesl): its weight is
    /// <c>(1 - 2|p|) / (2 falloff)</c> in the cube of 1 by 1 by 1. The text of Bevy's <c>LightProbe</c> gives a fade
    /// half as wide.
    /// </remarks>
    public Vector3 Falloff;

    /// <summary>
    /// The metres of the box that a reflection shows the cube on, along each axis of the entity, with the entity's
    /// position in its middle: the size of the room, Bevy's <c>ParallaxCorrection::Custom</c>.
    /// </summary>
    /// <remarks>
    /// Zero gives the box of <see cref="Size"/>, which is Bevy's <c>ParallaxCorrection::Auto</c>.
    /// </remarks>
    public Vector3 ReflectedSize;

    public Reflection() { }
}
