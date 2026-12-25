using System.Numerics;
using Magic.Ecs;
using Magic.Scripting;

namespace Magic.ScriptStreamer;

/// <summary>
/// Tells how often a behaviour runs its <see cref="IBehavior.Update"/> and <see cref="IBehavior.LateUpdate"/>, by its
/// distance from the nearest camera: the farther, the less often.
/// </summary>
internal static class Pacing
{
    /// <summary>
    /// Gets the frames between two updates of a behaviour at <paramref name="position"/>: 1 within
    /// <see cref="PacingSettings.FullRateMetres"/> of the nearest of <paramref name="cameras"/>, n at n times that
    /// distance, up to <see cref="PacingSettings.MaxIntervalFrames"/>.
    /// </summary>
    /// <remarks>
    /// It is 1 when there is no camera.
    /// </remarks>
    public static int GetIntervalFrames(Vector3 position, ReadOnlySpan<Vector3> cameras, PacingSettings settings)
    {
        if (cameras.IsEmpty)
            return 1;

        float nearest = float.MaxValue;
        foreach (Vector3 camera in cameras)
        {
            nearest = MathF.Min(nearest, Vector3.DistanceSquared(position, camera));
        }

        return (int)
            Math.Clamp(MathF.Ceiling(MathF.Sqrt(nearest) / settings.FullRateMetres), 1, settings.MaxIntervalFrames);
    }

    /// <summary>
    /// Whether the behaviour of <paramref name="entity"/> updates in frame <paramref name="frameIndex"/>.
    /// </summary>
    /// <remarks>
    /// The entities take turns by their ids, so that the far behaviours do not all update in the same frame.
    /// </remarks>
    public static bool IsDue(Entity entity, uint frameIndex, int intervalFrames) =>
        (frameIndex + (uint)entity.Id) % (uint)intervalFrames == 0;
}
