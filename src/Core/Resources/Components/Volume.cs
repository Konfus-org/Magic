using System.Numerics;
using Magic.Ecs;

namespace Magic.Resources.Components;

/// <summary>
/// The shape of a <see cref="Volume"/>.
/// </summary>
public enum VolumeShape : byte
{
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
/// A shape in space where the other components of the entity hold, such as a <see cref="PostProcess"/>.
/// </summary>
/// <remarks>
/// <para>
/// With no volume, they hold everywhere, under each volume.
/// </para>
/// <para>
/// The <see cref="Transform"/> of the entity places the volume: the shape at its position, turned by its rotation and
/// stretched by its scale. A volume with no transform holds nowhere. A point takes the components fully at
/// <see cref="BlendDistance"/> or more inside the shape, and less towards its surface, down to none at the surface.
/// Where volumes overlap, they apply in order of <see cref="Priority"/>, the lowest first, each moving the value
/// towards its own by its weight. The design is Unity HDRP's Volume (its global and local modes, its blend distance
/// and priority): "Understand volumes", High Definition RP 17.0
/// (https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@17.0/manual/understand-volumes.html).
/// </para>
/// <para>
/// A room that the sky must not light, with a soft edge 10 cm deep at its door, where the material's shader is the
/// renderer's effect that scales the sky's light:
/// <code>
/// [ { "id": 7018, "values": { "scale": { "x": 8, "y": 3, "z": 6 } } },
///   { "id": 7019, "values": { "blendDistance": 0.1 } },
///   { "id": 7008, "values": { "effects": [ { "id": 1234 } ] } } ]
/// </code>
/// The ids are those of the transform, the volume and the post process.
/// A round volume 4 m across: <c>"shape": "sphere"</c> with a scale of 4.
/// </para>
/// </remarks>
public record struct Volume : IComponent
{
    /// <summary>
    /// The shape of the volume.
    /// </summary>
    public VolumeShape Shape;

    /// <summary>
    /// Metres inside the volume's surface over which the components go from none to full.
    /// </summary>
    /// <remarks>
    /// 0 makes a hard edge.
    /// </remarks>
    public float BlendDistance;

    /// <summary>
    /// The order where volumes overlap: one of a higher priority applies after, over one of a lower.
    /// </summary>
    public int Priority;

    /// <summary>
    /// Gets how much of the components of an entity holds at <paramref name="point"/> of the world: 1 everywhere
    /// with no <paramref name="volume"/>; with one, 1 at <see cref="BlendDistance"/> or more inside, down to 0 at the
    /// surface and outside, and 0 with no <paramref name="transform"/>.
    /// </summary>
    /// <param name="volume">The volume of the entity, if it has one.</param>
    /// <param name="transform">The transform of the entity, which places a volume.</param>
    /// <param name="point">The point, in the world.</param>
    public static float GetWeight(Volume? volume, Transform? transform, Vector3 point)
    {
        if (volume is not { } shape)
            return 1;

        if (transform is not { } placed)
            return 0;

        Vector3 local = Vector3.Transform(point - placed.Position, Quaternion.Conjugate(placed.Rotation));
        Vector3 half = Vector3.Abs(placed.Scale) / 2;
        float least = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
        if (least <= 0)
            return 0;

        float depth;
        if (shape.Shape == VolumeShape.Sphere)
            depth = (1 - (local / half).Length()) * least;
        else
        {
            Vector3 inside = half - Vector3.Abs(local);
            depth = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
        }

        if (shape.BlendDistance > 0)
            return Math.Clamp(depth / shape.BlendDistance, 0, 1);

        return depth >= 0 ? 1 : 0;
    }
}
