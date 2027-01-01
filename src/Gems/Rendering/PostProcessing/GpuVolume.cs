using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Resources.Components;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>GpuVolume</c> in <c>PostProcessing/Effect/IPointEffect.slang</c>: where a
/// <see cref="Volume"/> is, or everywhere.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuVolume
{
    /// <summary>
    /// The rows of the matrix from the world to the volume's own space, in metres, with its center at 0.
    /// </summary>
    public Vector4 LocalFromWorldRow0;
    public Vector4 LocalFromWorldRow1;
    public Vector4 LocalFromWorldRow2;

    /// <summary>
    /// Half the size of the volume's box in metres, and the blend distance in metres in <c>W</c>.
    /// </summary>
    public Vector4 HalfSizeAndBlend;

    /// <summary>
    /// 0 everywhere, otherwise 1 plus the <see cref="VolumeShape"/> of the volume.
    /// </summary>
    public uint Shape;

    /// <summary>
    /// The volume that holds every point, with a weight of 1.
    /// </summary>
    public static GpuVolume Everywhere =>
        new()
        {
            LocalFromWorldRow0 = Vector4.UnitX,
            LocalFromWorldRow1 = Vector4.UnitY,
            LocalFromWorldRow2 = Vector4.UnitZ,
            HalfSizeAndBlend = new Vector4(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 0),
        };

    /// <summary>
    /// Creates the row of a volume whose entity is at <paramref name="transform"/>.
    /// </summary>
    /// <remarks>
    /// Its shape is stretched by the scale, but turned and placed with no scale, so that the blend is in metres.
    /// </remarks>
    public static GpuVolume Create(in Transform transform, in Volume volume)
    {
        Matrix4x4 worldFromLocal =
            Matrix4x4.CreateFromQuaternion(transform.Rotation) * Matrix4x4.CreateTranslation(transform.Position);
        Matrix4x4.Invert(worldFromLocal, out Matrix4x4 localFromWorld);

        // Row vectors: local = world * localFromWorld, so each local axis is a column of localFromWorld.
        return new GpuVolume
        {
            LocalFromWorldRow0 = new Vector4(
                localFromWorld.M11,
                localFromWorld.M21,
                localFromWorld.M31,
                localFromWorld.M41
            ),
            LocalFromWorldRow1 = new Vector4(
                localFromWorld.M12,
                localFromWorld.M22,
                localFromWorld.M32,
                localFromWorld.M42
            ),
            LocalFromWorldRow2 = new Vector4(
                localFromWorld.M13,
                localFromWorld.M23,
                localFromWorld.M33,
                localFromWorld.M43
            ),
            HalfSizeAndBlend = new Vector4(Vector3.Abs(transform.Scale) / 2, Math.Max(volume.BlendDistance, 0)),
            Shape = 1 + (uint)volume.Shape,
        };
    }
}
