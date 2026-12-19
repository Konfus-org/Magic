using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Resources;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>GpuInstance</c> in <c>World/World.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuInstance
{
    public GpuAffine WorldFromLocal;
    public GpuAffine PreviousWorldFromLocal;

    /// <summary>
    /// The inverse transpose of the 3x3 of <see cref="WorldFromLocal"/>: three rows.
    /// </summary>
    public Vector3 LocalFromWorldTransposeX;
    public Vector3 LocalFromWorldTransposeY;
    public Vector3 LocalFromWorldTransposeZ;
    public uint Flags;
    public uint Mesh;
    public uint Material;
    public uint Batch;

    /// <summary>
    /// The row of <see cref="GpuFailures"/> that it shows, or 0 for none.
    /// </summary>
    public uint Failure;

    /// <summary>
    /// The first draw of its draw group, its batch and its mesh, whose instances draw together: its index in
    /// <c>GpuWorld.Draws</c>. The group has a draw for each level of detail of the mesh, from it on.
    /// </summary>
    public uint FirstDraw;
}

/// <summary>
/// The flags of an instance, as <c>World/World.slang</c>'s <c>MESH_FLAGS_*</c>.
/// </summary>
[Flags]
public enum InstanceBits : uint
{
    None = 0,
    ShadowCaster = 1u << 26,

    /// <summary>
    /// Its material shader declares Porous = 1: light goes through the gaps of its surface, so a gem that finds what
    /// covers a point can treat it as part open, not as a solid. Magic's own bit, which Bevy's mesh flags do not use.
    /// </summary>
    Porous = 1u << 27,

    SignDeterminantModel3x3 = 1u << 31,
}

/// <summary>
/// An affine transform as four rows: the three axes, then the translation.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuAffine(Vector3 X, Vector3 Y, Vector3 Z, Vector3 W)
{
    public static GpuAffine From(in Matrix4x4 m) =>
        new(new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33), new(m.M41, m.M42, m.M43));
}
