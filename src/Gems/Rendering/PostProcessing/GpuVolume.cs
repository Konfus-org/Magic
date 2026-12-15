using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>GpuVolume</c> in <c>Effect/IPointEffect.slang</c>: where the volume of a
/// <see cref="Ecs.Components.PostProcessing"/> is.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuVolume
{
    /// <summary>
    /// The rows of the matrix from the world to the volume's own space, in metres, with its centre at 0.
    /// </summary>
    public Vector4 LocalFromWorldRow0;
    public Vector4 LocalFromWorldRow1;
    public Vector4 LocalFromWorldRow2;

    /// <summary>
    /// Half the size of the volume's box in metres, and the blend distance in metres in <c>W</c>.
    /// </summary>
    public Vector4 HalfSizeAndBlend;

    /// <summary>
    /// The <see cref="PostProcessingShape"/> of the volume.
    /// </summary>
    public uint Shape;

    public uint Pad0;

    public uint Pad1;

    public uint Pad2;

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
    /// The row of a volume whose entity is at <paramref name="transform"/>: its shape stretched by the scale, turned
    /// and placed with no scale, so that the blend is in metres.
    /// </summary>
    public static GpuVolume Create(in Transform transform, in Ecs.Components.PostProcessing volume)
    {
        Matrix4x4 worldFromLocal =
            Matrix4x4.CreateFromQuaternion(transform.Rotation) * Matrix4x4.CreateTranslation(transform.Position);
        Matrix4x4.Invert(worldFromLocal, out Matrix4x4 m);

        // Row vectors: local = world * m, so each local axis is a column of m.
        return new GpuVolume
        {
            LocalFromWorldRow0 = new Vector4(m.M11, m.M21, m.M31, m.M41),
            LocalFromWorldRow1 = new Vector4(m.M12, m.M22, m.M32, m.M42),
            LocalFromWorldRow2 = new Vector4(m.M13, m.M23, m.M33, m.M43),
            HalfSizeAndBlend = new Vector4(Vector3.Abs(transform.Scale) / 2, Math.Max(volume.BlendDistance, 0)),
            Shape = (uint)volume.Shape,
        };
    }
}
