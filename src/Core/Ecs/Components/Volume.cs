namespace Magic.Ecs.Components;

/// <summary>
/// A box of space that changes what holds inside it. Its entity's <see cref="Transform"/> places it: a box of 1 m on
/// each side at its position, turned by its rotation and stretched by its scale. What it changes are the override
/// components on the same entity, such as <see cref="SkyOcclusionVolume"/>.
/// </summary>
/// <remarks>
/// <para>
/// A point takes each override fully at <see cref="BlendDistance"/> or more inside the box, and less towards its faces,
/// down to none at a face. Where boxes overlap, they apply in order of <see cref="Priority"/>, the lowest first, each
/// moving the value towards its own by its weight. The design is Unity HDRP's local Volume (its blend distance and
/// priority), applied to each point and not to the camera, as Unreal's lighting volumes are.
/// </para>
/// <para>
/// A room that the sky must not light, with a soft edge 10 cm deep at its door:
/// <code>
/// { "Transform": { "scale": { "x": 8, "y": 3, "z": 6 } }, "Volume": { "blendDistance": 0.1 },
///   "SkyOcclusionVolume": { "skyDiffuse": 0, "skySpecular": 0 } }
/// </code>
/// </para>
/// </remarks>
public record struct Volume : IComponent
{
    /// <summary>
    /// Metres inside the box's faces over which its overrides go from none to full. 0 makes a hard edge.
    /// </summary>
    public float BlendDistance;

    /// <summary>
    /// The order where boxes overlap: a box of a higher priority applies after, over one of a lower.
    /// </summary>
    public int Priority;

    public Volume() { }
}

/// <summary>
/// The override of a <see cref="Volume"/> that scales the sky's light inside it, on top of what the sky's occlusion
/// gives. Use it where the sky's occlusion leaks, such as the inside of a building.
/// </summary>
public record struct SkyOcclusionVolume : IComponent
{
    /// <summary>
    /// The part of the sky's diffuse light that reaches a point inside, from 0 to 1.
    /// </summary>
    public float SkyDiffuse = 1;

    /// <summary>
    /// The part of the sky's specular light, its reflection, that reaches a point inside, from 0 to 1.
    /// </summary>
    public float SkySpecular = 1;

    public SkyOcclusionVolume() { }
}
