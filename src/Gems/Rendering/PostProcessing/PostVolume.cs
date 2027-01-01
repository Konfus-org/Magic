using System.Numerics;
using Magic.Resources.Components;

namespace Magic.PostProcessing;

/// <summary>
/// Where the components of one entity hold.
/// </summary>
/// <remarks>
/// It has the row of the entity's <see cref="Resources.Components.Volume"/>, the sphere around it, its priority, and the
/// volume and the transform of the entity. An entity with no volume holds everywhere, with a sphere of no end.
/// </remarks>
internal readonly record struct PostVolume(
    GpuVolume Volume,
    Vector4 Sphere,
    int Priority,
    Volume? Shape,
    Transform? Transform
)
{
    /// <summary>
    /// Creates the place of an entity from its <paramref name="shape"/> and its <paramref name="transform"/>.
    /// </summary>
    /// <remarks>
    /// An entity with no volume is everywhere, under every volume. A volume with no place or no size holds nowhere, as
    /// <see cref="Volume.GetWeight"/> says: it has no value.
    /// </remarks>
    public static PostVolume? Create(Volume? shape, Transform? transform)
    {
        if (shape is not { } volume)
        {
            return new PostVolume(
                GpuVolume.Everywhere,
                new Vector4(0, 0, 0, float.PositiveInfinity),
                int.MinValue,
                null,
                null
            );
        }

        if (transform is not { } placed)
            return null;

        Vector3 size = Vector3.Abs(placed.Scale);
        if (MathF.Min(size.X, MathF.Min(size.Y, size.Z)) <= 0)
            return null;

        return new PostVolume(
            GpuVolume.Create(placed, volume),
            new Vector4(placed.Position, size.Length() / 2),
            volume.Priority,
            volume,
            placed
        );
    }

    /// <summary>
    /// Gets how much of the components holds at <paramref name="point"/> of the world, from 0 to 1.
    /// </summary>
    public float GetWeight(Vector3 point) => Resources.Components.Volume.GetWeight(Shape, Transform, point);
}
