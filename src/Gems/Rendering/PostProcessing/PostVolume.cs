using System.Numerics;
using Magic.Ecs.Components;

namespace Magic.PostProcessing;

/// <summary>
/// Where one <see cref="Ecs.Components.PostProcessing"/> of the world holds: the row of its shape, the sphere around
/// it, its priority, and the transform and the component of its entity. One that holds everywhere has a sphere of no
/// end.
/// </summary>
internal readonly record struct PostVolume(
    GpuVolume Volume,
    Vector4 Sphere,
    int Priority,
    Transform Transform,
    Ecs.Components.PostProcessing Source
)
{
    /// <summary>
    /// Makes the place of <paramref name="source"/> from the transform of its entity. One that holds everywhere is
    /// under every volume. A volume with no place or no size holds nowhere, as
    /// <see cref="Ecs.Components.PostProcessing.GetWeight"/> says: it has no value.
    /// </summary>
    public static PostVolume? From(in Ecs.Components.PostProcessing source, Transform? transform)
    {
        if (source.Shape == PostProcessingShape.Everywhere)
        {
            return new PostVolume(
                GpuVolume.Everywhere,
                new Vector4(0, 0, 0, float.PositiveInfinity),
                int.MinValue,
                default,
                source
            );
        }

        if (transform is not { } placed)
            return null;

        Vector3 size = Vector3.Abs(placed.Scale);
        if (MathF.Min(size.X, MathF.Min(size.Y, size.Z)) <= 0)
            return null;

        return new PostVolume(
            GpuVolume.Create(placed, source),
            new Vector4(placed.Position, size.Length() / 2),
            source.Priority,
            placed,
            source
        );
    }

    /// <summary>
    /// Gets how much of the effects holds at <paramref name="point"/> of the world, from 0 to 1.
    /// </summary>
    public float GetWeight(Vector3 point) => Source.GetWeight(Transform, point);
}
