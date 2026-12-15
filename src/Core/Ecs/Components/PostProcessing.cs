using System.Numerics;

namespace Magic.Ecs.Components;

/// <summary>
/// Where the effects of a <see cref="PostProcessing"/> hold.
/// </summary>
public enum PostProcessingShape : byte
{
    /// <summary>
    /// The whole world, under each volume. The blend distance and the priority do not apply.
    /// </summary>
    Everywhere,

    /// <summary>
    /// A box of 1 m on each side, stretched by the scale of the entity.
    /// </summary>
    Box,

    /// <summary>
    /// A sphere of 1 m across, stretched by the scale of the entity.
    /// </summary>
    /// <remarks>
    /// With a scale that is not the same on each axis, the blend distance is exact along the shortest axis and longer
    /// along the others.
    /// </remarks>
    Sphere,
}

/// <summary>
/// The effects that change the picture, in the order that they run, and where they hold: everywhere, or in a volume,
/// which is a shape in space.
/// </summary>
/// <remarks>
/// <para>
/// Each effect is a material whose shader implements an effect contract of the shader library. A point effect
/// (<c>IPointEffect</c>) holds at each point of the world, so it shows from outside a volume, as Unreal's lighting
/// volumes do. A pixel effect (<c>IPixelEffect</c>) changes the picture, and a camera effect (<c>ICameraEffect</c>)
/// sets values of a gem, such as the bloom's: both fade in as the camera goes into a volume.
/// </para>
/// <para>
/// The <see cref="Transform"/> of the entity places a volume: the shape at its position, turned by its rotation and
/// stretched by its scale. A point takes each effect fully at <see cref="BlendDistance"/> or more inside the shape,
/// and less towards its surface, down to none at the surface. Where volumes overlap, they apply in order of
/// <see cref="Priority"/>, the lowest first, each moving the value towards its own by its weight. The design is Unity
/// HDRP's Volume (its global and local modes, its blend distance and priority).
/// </para>
/// <para>
/// A room that the sky must not light, with a soft edge 10 cm deep at its door, where the material's shader is the
/// renderer's effect that scales the sky's light:
/// <code>
/// { "Transform": { "scale": { "x": 8, "y": 3, "z": 6 } },
///   "PostProcessing": { "shape": "box", "blendDistance": 0.1, "effects": [ { "id": 1234 } ] } }
/// </code>
/// A round volume 4 m across: <c>"shape": "sphere"</c> with a scale of 4.
/// </para>
/// </remarks>
public record struct PostProcessing : IComponent
{
    public MaterialSlots Effects;

    /// <summary>
    /// Where the effects hold.
    /// </summary>
    public PostProcessingShape Shape;

    /// <summary>
    /// Metres inside the volume's surface over which its effects go from none to full. 0 makes a hard edge.
    /// </summary>
    public float BlendDistance;

    /// <summary>
    /// The order where volumes overlap: one of a higher priority applies after, over one of a lower.
    /// </summary>
    public int Priority;

    /// <summary>
    /// Gets how much of the effects holds at <paramref name="point"/> of the world: 1 everywhere for
    /// <see cref="PostProcessingShape.Everywhere"/>. For a volume, 1 at <see cref="BlendDistance"/> or more inside,
    /// down to 0 at the surface and outside.
    /// </summary>
    /// <param name="transform">The transform of the entity, which places a volume.</param>
    /// <param name="point">The point, in the world.</param>
    public readonly float GetWeight(in Transform transform, Vector3 point)
    {
        if (Shape == PostProcessingShape.Everywhere)
            return 1;

        Vector3 local = Vector3.Transform(point - transform.Position, Quaternion.Conjugate(transform.Rotation));
        Vector3 half = Vector3.Abs(transform.Scale) / 2;
        float least = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
        if (least <= 0)
            return 0;

        float depth;
        if (Shape == PostProcessingShape.Sphere)
        {
            depth = (1 - (local / half).Length()) * least;
        }
        else
        {
            Vector3 inside = half - Vector3.Abs(local);
            depth = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
        }

        if (BlendDistance > 0)
            return Math.Clamp(depth / BlendDistance, 0, 1);

        return depth >= 0 ? 1 : 0;
    }
}
