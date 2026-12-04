using System.Collections.Immutable;
using System.Numerics;
using Magic.Utils;

namespace Magic.Assets;

/// <summary>
/// The convex shape of a <see cref="Model"/>: the planes of its faces. A point is inside when it is behind each plane.
/// </summary>
/// <remarks>
/// The model must be convex: each of its triangles gives a plane, and the shape is what is behind them all, so a model
/// with a dent gives a shape with the dent's part cut off. The planes are in the model's space, with the normal in
/// <c>XYZ</c>, out of the shape, and its offset in <c>W</c>: a point <c>p</c> is on the plane where
/// <c>Dot(XYZ, p) + W</c> is 0.
/// </remarks>
public sealed class ConvexHull
{
    /// <summary>
    /// The most planes of a shape. A test of a point reads each one, so a shape of more costs more for each test.
    /// </summary>
    public const int MaxPlanes = 64;

    /// <summary>
    /// How far two planes can differ, in the cosine of their angle and in metres of offset, and still be one face.
    /// </summary>
    private const float SameFace = 1e-3f;

    /// <summary>
    /// The planes of the faces of this shape, at most <see cref="MaxPlanes"/>.
    /// </summary>
    public required ImmutableArray<Vector4> Planes { get; init; }

    /// <summary>
    /// The distance from the model's origin to its farthest vertex, in the model's space.
    /// </summary>
    public required float Radius { get; init; }

    /// <summary>
    /// Makes the shape of <paramref name="model"/>. It fails when the model has no triangle with an area, or more
    /// faces than <see cref="MaxPlanes"/>.
    /// </summary>
    public static Result<ConvexHull> Create(Model model)
    {
        Vector3 sum = Vector3.Zero;
        float radius = 0;
        int count = 0;
        foreach (Mesh mesh in model.Meshes)
        {
            foreach (Vertex vertex in mesh.Vertices.Span)
            {
                sum += vertex.Position;
                radius = MathF.Max(radius, vertex.Position.Length());
                count++;
            }
        }

        if (count == 0)
            return Result.Failure("the model has no vertices.");

        // A point inside a convex model, which tells the side of each plane that is out of the shape.
        Vector3 inside = sum / count;
        ImmutableArray<Vector4>.Builder planes = ImmutableArray.CreateBuilder<Vector4>();
        foreach (Mesh mesh in model.Meshes)
        {
            ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
            ReadOnlySpan<uint> indices = mesh.Indices.Span;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = vertices[(int)indices[i]].Position;
                Vector3 cross = Vector3.Cross(
                    vertices[(int)indices[i + 1]].Position - a,
                    vertices[(int)indices[i + 2]].Position - a
                );
                if (cross.LengthSquared() < 1e-12f)
                    continue;

                Vector3 normal = Vector3.Normalize(cross);
                float offset = -Vector3.Dot(normal, a);
                if (Vector3.Dot(normal, inside) + offset > 0)
                {
                    normal = -normal;
                    offset = -offset;
                }

                Vector4 plane = new(normal, offset);
                bool isNew = true;
                foreach (Vector4 other in planes)
                {
                    isNew &=
                        Vector3.Dot(normal, new Vector3(other.X, other.Y, other.Z)) < 1 - SameFace
                        || MathF.Abs(offset - other.W) > SameFace;
                }

                if (!isNew)
                    continue;

                if (planes.Count == MaxPlanes)
                    return Result.Failure($"the model has more than {MaxPlanes} faces.");

                planes.Add(plane);
            }
        }

        if (planes.Count == 0)
            return Result.Failure("the model has no triangle with an area.");

        return Result.Success(new ConvexHull { Planes = planes.ToImmutable(), Radius = radius });
    }
}
