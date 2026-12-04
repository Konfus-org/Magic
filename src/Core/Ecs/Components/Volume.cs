using System.Numerics;
using Magic.Assets;

namespace Magic.Ecs.Components;

/// <summary>
/// The form of a <see cref="Volume"/>.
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

    /// <summary>
    /// The convex shape of <see cref="Volume.Mesh"/> (<see cref="ConvexHull"/>), stretched by the scale of the entity.
    /// </summary>
    Convex,
}

/// <summary>
/// A shape in space that changes what holds inside it. Its entity's <see cref="Transform"/> places it: the shape at
/// its position, turned by its rotation and stretched by its scale. What it changes are the effects of
/// the <see cref="PostProcessing"/> on the same entity.
/// </summary>
/// <remarks>
/// <para>
/// A point takes each effect fully at <see cref="BlendDistance"/> or more inside the shape, and less towards its
/// surface, down to none at the surface. Where volumes overlap, they apply in order of <see cref="Priority"/>, the
/// lowest first, each moving the value towards its own by its weight. The design is Unity HDRP's local Volume (its
/// blend distance and priority). A point effect applies at each point of the world, as Unreal's lighting volumes do,
/// and a pixel or camera effect by the weight at the camera.
/// </para>
/// <para>
/// <see cref="GetWeight"/> tells how far inside a point is, which a gem also uses to tell what is in the volume.
/// </para>
/// <para>
/// A room that the sky must not light, with a soft edge 10 cm deep at its door, where the material's shader is the
/// renderer's effect that scales the sky's light:
/// <code>
/// { "Transform": { "scale": { "x": 8, "y": 3, "z": 6 } }, "Volume": { "blendDistance": 0.1 },
///   "PostProcessing": { "effects": [ { "id": 1234 } ] } }
/// </code>
/// A round volume 4 m across: <c>"Volume": { "shape": "sphere" }</c> with a scale of 4.
/// </para>
/// </remarks>
public record struct Volume : IComponent
{
    /// <summary>
    /// The form of the volume.
    /// </summary>
    public VolumeShape Shape;

    /// <summary>
    /// The model whose convex shape the volume has, for <see cref="VolumeShape.Convex"/>.
    /// </summary>
    public Handle<Model> Mesh;

    /// <summary>
    /// Metres inside the volume's surface over which its effects go from none to full. 0 makes a hard edge.
    /// </summary>
    public float BlendDistance;

    /// <summary>
    /// The order where volumes overlap: one of a higher priority applies after, over one of a lower.
    /// </summary>
    public int Priority;

    public Volume() { }

    /// <summary>
    /// Gets how much of the volume holds at <paramref name="point"/> of the world: 1 at <see cref="BlendDistance"/> or
    /// more inside, down to 0 at the surface and outside.
    /// </summary>
    /// <param name="transform">The transform of the volume's entity.</param>
    /// <param name="point">The point, in the world.</param>
    /// <param name="planes">
    /// The <see cref="ConvexHull.Planes"/> of <see cref="Mesh"/>, for <see cref="VolumeShape.Convex"/>. With none, a
    /// convex volume holds nowhere.
    /// </param>
    public readonly float GetWeight(in Transform transform, Vector3 point, ReadOnlySpan<Vector4> planes = default)
    {
        Vector3 local = Vector3.Transform(point - transform.Position, Quaternion.Conjugate(transform.Rotation));
        Vector3 half = Vector3.Abs(transform.Scale) / 2;
        float least = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
        if (least <= 0)
            return 0;

        float depth;
        switch (Shape)
        {
            case VolumeShape.Sphere:
                depth = (1 - (local / half).Length()) * least;
                break;
            case VolumeShape.Convex:
                if (planes.IsEmpty)
                    return 0;

                depth = float.PositiveInfinity;
                foreach (Vector4 plane in planes)
                {
                    // The plane after the scale: its normal divides by the scale, and is then not of length 1.
                    Vector3 normal = new Vector3(plane.X, plane.Y, plane.Z) / (half * 2);
                    depth = MathF.Min(depth, -(Vector3.Dot(normal, local) + plane.W) / normal.Length());
                }

                break;
            case VolumeShape.Box:
            default:
                Vector3 inside = half - Vector3.Abs(local);
                depth = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
                break;
        }

        if (BlendDistance > 0)
            return Math.Clamp(depth / BlendDistance, 0, 1);

        return depth >= 0 ? 1 : 0;
    }
}
