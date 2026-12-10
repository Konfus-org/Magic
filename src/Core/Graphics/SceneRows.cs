using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Media;

namespace Magic.Graphics;

// The scene's rows that the shaders read, and the twins of the structs of Scene/Scene.slang: scalar layout, matrices
// row-major.

/// <summary>
/// The twin of <c>GpuMesh</c> in <c>Scene/Scene.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuMesh
{
    public uint FirstIndex;
    public uint IndexCount;
    public int VertexOffset;
    public uint VertexCount;
    public Vector3 AabbCenter;
    public float BoundingRadius;
    public Vector3 AabbHalfExtents;
    public uint Pad;
}

/// <summary>
/// An affine transform as four rows: the three axes, then the translation.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuAffine(Vector3 X, Vector3 Y, Vector3 Z, Vector3 W)
{
    public static GpuAffine From(in Matrix4x4 m) =>
        new(new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33), new(m.M41, m.M42, m.M43));
}

/// <summary>
/// The twin of <c>GpuInstance</c> in <c>Scene/Scene.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuInstance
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
    /// Its draw group: its batch and its mesh, whose instances draw together. Its index in
    /// <c>GpuScene.Groups</c>.
    /// </summary>
    public uint Group;

    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// The flags of an instance, as <c>Scene/Scene.slang</c>'s <c>MESH_FLAGS_*</c>.
/// </summary>
[Flags]
public enum InstanceBits : uint
{
    None = 0,

    /// <summary>
    /// The prepass draws the instance, so the prepass depth at its pixels is its own: its material is opaque or
    /// masked, and no light goes through it. Magic's own bit, which Bevy's mesh flags do not use.
    /// </summary>
    InPrepass = 1u << 25,
    ShadowCaster = 1u << 26,

    /// <summary>
    /// Its material shader declares Porous = 1: light goes through the gaps of its surface, so a gem that finds what
    /// covers a point can treat it as part open, not as a solid. Magic's own bit, which Bevy's mesh flags do not use.
    /// </summary>
    Porous = 1u << 27,

    SignDeterminantModel3x3 = 1u << 31,
}

/// <summary>
/// The twin of <c>SceneConstants</c> in <c>Scene/Scene.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct SceneConstants
{
    public uint Vertices;
    public uint Indices;
    public uint Meshes;
    public uint Instances;
    public uint Materials;
    public uint InstanceCount;
    public uint FrameCount;
    public uint Failures;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
    public uint Pad3;
}

/// <summary>
/// A mesh of a <c>GpuScene</c>: the model it is of, its index in the model, and its part of the pools.
/// </summary>
public readonly record struct SceneMesh(
    Handle<Model> Model,
    int Index,
    int FirstIndex,
    int IndexCount,
    int VertexOffset
);

/// <summary>
/// Where in the frame a batch draws: Bevy's <c>RenderPhaseType</c>, from its material's alpha mode and transmission.
/// </summary>
public enum BatchPhase : byte
{
    Opaque,

    /// <summary>
    /// Opaque, with what is under the material's alpha cutoff cut out.
    /// </summary>
    Masked,

    /// <summary>
    /// Light goes through it: it draws over the opaque picture and refracts it, each instance on its own, back to
    /// front.
    /// </summary>
    Transmissive,

    /// <summary>
    /// It blends over what is behind it, each instance on its own, back to front.
    /// </summary>
    Transparent,
}

/// <summary>
/// The twin of <c>GpuVolume</c> in <c>Effect/IPointEffect.slang</c>: where a <see cref="Volume"/> is.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuVolume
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
    /// The <see cref="VolumeShape"/> of the volume.
    /// </summary>
    public uint Shape;

    /// <summary>
    /// Where the planes of a convex volume start in the buffer of the row, in bytes. Each is 16 bytes: its normal out
    /// of the shape and its offset, in the volume's own space in metres.
    /// </summary>
    public uint FirstPlane;

    public uint PlaneCount;

    public uint Pad;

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
    /// and placed with no scale, so that the blend is in metres. The planes of a convex volume are set at upload.
    /// </summary>
    public static GpuVolume Create(in Transform transform, in Volume volume)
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

/// <summary>
/// The twin of <c>GpuBatch</c> in <c>Scene/Scene.slang</c>: where a batch's draws go, what it draws into, and where
/// its kept instances go in each list's slots.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuBatch
{
    public uint FirstDraw;
    public uint MaxDraws;
    public uint Flags;

    /// <summary>
    /// The batch's first slot in each list: the instances of the batches before it, so that each batch has a slot for
    /// each of its instances.
    /// </summary>
    public uint FirstSlot;
}

/// <summary>
/// What a batch is, as the <c>BATCH_FLAGS_*</c> of <c>Scene/Scene.slang</c>.
/// </summary>
[Flags]
internal enum BatchFlags : uint
{
    None = 0,

    /// <summary>
    /// It is opaque or masked: it draws in the prepass, where its instances occlude and are culled by the depth
    /// pyramid, and into the auxiliary views.
    /// </summary>
    Opaque = 1u << 0,
}

/// <summary>
/// The twin of <c>ClusteredLight</c> in <c>Scene/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuClusteredLight
{
    public Vector4 LightCustomData;
    public Vector4 ColorInverseSquareRange;
    public Vector4 PositionRadius;
    public uint Flags;
    public float ShadowDepthBias;
    public float ShadowNormalBias;
    public float SpotLightTanAngle;
    public float SoftShadowSize;
    public float ShadowMapNearZ;
    public uint Pad0;
    public uint Pad1;
}
