using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;

namespace Magic.ForwardRendering;

// The C# twins of the structs that the shaders read. Each has the bytes of its Slang struct, whose module its summary
// names: scalar layout, matrices row-major.

/// <summary>
/// The twin of <c>GpuView</c> in <c>ForwardRendering/View.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuView
{
    public Matrix4x4 ClipFromWorld;
    public Matrix4x4 UnjitteredClipFromWorld;
    public Matrix4x4 WorldFromClip;
    public Matrix4x4 WorldFromView;
    public Matrix4x4 ViewFromWorld;
    public Matrix4x4 ClipFromView;
    public Matrix4x4 ViewFromClip;
    public Matrix4x4 PreviousViewFromWorld;
    public Matrix4x4 PreviousClipFromWorld;
    public Matrix4x4 PreviousUnjitteredClipFromWorld;
    public Matrix4x4 PreviousClipFromView;
    public Vector3 WorldPosition;
    public float Exposure;
    public Vector4 Viewport;
    public FrustumPlanes Frustum;
    public Vector2 Jitter;
    public float MipBias;
    public uint FrameCount;

    /// <summary>
    /// The rows of the volumes that scale the sky's light; a count of 0 for a view that reads none.
    /// </summary>
    public GpuPointEffects SkyOcclusionEffects;

    /// <summary>
    /// The rows of the volumes that set the ambient light; a count of 0 for a view that reads none.
    /// </summary>
    public GpuPointEffects AmbientEffects;

    /// <summary>
    /// The row of a view that does not move, such as a light's view: it has no motion, no jitter and no frustum.
    /// </summary>
    public static GpuView CreateStill(
        Matrix4x4 viewFromWorld,
        Matrix4x4 clipFromView,
        Matrix4x4 clipFromWorld,
        float size,
        float exposure,
        uint frameCount
    )
    {
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);
        Matrix4x4.Invert(clipFromView, out Matrix4x4 viewFromClip);

        return new GpuView
        {
            ClipFromWorld = clipFromWorld,
            UnjitteredClipFromWorld = clipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = worldFromView,
            ViewFromWorld = viewFromWorld,
            ClipFromView = clipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = viewFromWorld,
            PreviousClipFromWorld = clipFromWorld,
            PreviousUnjitteredClipFromWorld = clipFromWorld,
            PreviousClipFromView = clipFromView,
            WorldPosition = worldFromView.Translation,
            Exposure = exposure,
            Viewport = new Vector4(0, 0, size, size),
            FrameCount = frameCount,
        };
    }
}

/// <summary>
/// The twin of <c>ContactShadowConstants</c> in <c>ForwardRendering/ContactShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ContactShadowConstants
{
    public uint View;
    public uint Depth;
    public uint DepthLinearSampler;
    public uint DepthNearestSampler;
    public uint Mask;
    public Vector3 DirectionToLight;
    public uint LinearSteps;
    public float Thickness;
    public float Length;
    public uint FrameCount;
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
/// The twin of <c>PointEffectsRef</c> in <c>Effect/IPointEffect.slang</c>: the rows of one point effect that a view
/// sees, in order of priority.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuPointEffects
{
    public uint Rows;
    public uint First;
    public uint Count;
}

/// <summary>
/// Six planes of a frustum, each as its normal into the frustum and its distance.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct FrustumPlanes
{
    public Vector4 Left;

    public Vector4 Right;

    public Vector4 Bottom;

    public Vector4 Top;

    public Vector4 Near;

    public Vector4 Far;

    /// <summary>
    /// Bevy's <c>Frustum::from_clip_from_world</c>: the six half-spaces of <paramref name="clipFromWorld"/>, each
    /// facing in, with reversed depth. An orthographic view has a far plane. A perspective view with no far plane has
    /// one that holds every point, (0, 0, 0, 1).
    /// </summary>
    public static FrustumPlanes FromClipFromWorld(in Matrix4x4 clipFromWorld)
    {
        // Gribb and Hartmann: with row vectors, the clip coordinates are the dot products with the columns.
        Vector4 x = new(clipFromWorld.M11, clipFromWorld.M21, clipFromWorld.M31, clipFromWorld.M41);
        Vector4 y = new(clipFromWorld.M12, clipFromWorld.M22, clipFromWorld.M32, clipFromWorld.M42);
        Vector4 z = new(clipFromWorld.M13, clipFromWorld.M23, clipFromWorld.M33, clipFromWorld.M43);
        Vector4 w = new(clipFromWorld.M14, clipFromWorld.M24, clipFromWorld.M34, clipFromWorld.M44);
        Vector3 far = new(z.X, z.Y, z.Z);

        // Reversed depth: the near plane holds z <= w and the far plane z >= 0.
        return new FrustumPlanes
        {
            Left = ToHalfSpace(w + x),
            Right = ToHalfSpace(w - x),
            Bottom = ToHalfSpace(w + y),
            Top = ToHalfSpace(w - y),
            Near = ToHalfSpace(w - z),
            Far = far.LengthSquared() < 1e-12f ? new Vector4(0, 0, 0, 1) : ToHalfSpace(z),
        };
    }

    /// <summary>
    /// The six planes, in the order of the fields.
    /// </summary>
    public readonly ReadOnlySpan<Vector4> AsSpan() => MemoryMarshal.CreateReadOnlySpan(in Left, 6);

    /// <summary>
    /// This frustum without its near plane, as Bevy tests the casters of a directional light's cascade with
    /// <c>intersects_obb(aabb, world_from_local, false, true)</c>: a caster between the light and the near plane casts.
    /// </summary>
    public readonly FrustumPlanes WithoutNear() => this with { Near = new Vector4(0, 0, 0, 1) };

    /// <summary>
    /// Bevy's <c>Frustum::from_clip_from_world_custom_far</c>: this frustum, which ends <paramref name="far"/> metres in
    /// front of the view of <paramref name="viewFromWorld"/>.
    /// </summary>
    public readonly FrustumPlanes WithFar(in Matrix4x4 viewFromWorld, float far)
    {
        // The view's z is the distance in front of it: the half-space holds far - z >= 0.
        Vector4 forward = new(viewFromWorld.M13, viewFromWorld.M23, viewFromWorld.M33, viewFromWorld.M43);

        return this with
        {
            Far = ToHalfSpace(new Vector4(-forward.X, -forward.Y, -forward.Z, far - forward.W)),
        };
    }

    /// <summary>
    /// Bevy's <c>HalfSpace::new</c>: the plane scaled so that its normal has a length of 1.
    /// </summary>
    private static Vector4 ToHalfSpace(Vector4 plane) => plane / new Vector3(plane.X, plane.Y, plane.Z).Length();
}

/// <summary>
/// The twin of <c>GpuMesh</c> in <c>ForwardRendering/Scene.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuMesh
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
internal record struct GpuAffine(Vector3 X, Vector3 Y, Vector3 Z, Vector3 W)
{
    public static GpuAffine From(in Matrix4x4 m) =>
        new(new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33), new(m.M41, m.M42, m.M43));
}

/// <summary>
/// The twin of <c>GpuInstance</c> in <c>ForwardRendering/Scene.slang</c>.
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
    /// The row of <see cref="Failures"/> that it shows, or 0 for none.
    /// </summary>
    public uint Failure;

    /// <summary>
    /// Its draw group: its batch and its mesh, whose instances draw together. Its index in
    /// <see cref="GpuScene.Groups"/>.
    /// </summary>
    public uint Group;

    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// The flags of an instance, as <c>ForwardRendering/Scene.slang</c>'s <c>MESH_FLAGS_*</c>.
/// </summary>
[Flags]
internal enum InstanceFlags : uint
{
    None = 0,

    /// <summary>
    /// The bit where the alpha mode starts.
    /// </summary>
    AlphaModeShift = 21,

    /// <summary>
    /// The three bits of the material's <see cref="Assets.AlphaMode"/>, from bit <see cref="AlphaModeShift"/>, as
    /// <c>MESH_FLAGS_ALPHA_MODE_BITS</c>.
    /// </summary>
    AlphaModeBits = 7u << 21,

    /// <summary>
    /// The prepass draws the instance, so the prepass depth at its pixels is its own: its material is opaque or
    /// masked, and no light goes through it. Magic's own bit, which Bevy's mesh flags do not use.
    /// </summary>
    InPrepass = 1u << 25,
    ShadowCaster = 1u << 26,

    /// <summary>
    /// Its material shader declares Porous = 1: a sky occlusion gem fades the sky through it, from the solid surfaces
    /// under it to the top of what covers it. Magic's own bit, which Bevy's mesh flags do not use.
    /// </summary>
    PorousToSky = 1u << 27,

    ShadowReceiver = 1u << 29,
    SignDeterminantModel3x3 = 1u << 31,
}

/// <summary>
/// The twin of <c>SceneConstants</c> in <c>ForwardRendering/Scene.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SceneConstants
{
    public uint Vertices;
    public uint Indices;
    public uint Meshes;
    public uint Instances;
    public uint Materials;
    public uint InstanceCount;
    public uint MeshCount;
    public uint FrameCount;
    public uint Failures;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// The twin of <c>GpuBatch</c> in <c>GpuCulling/Cull.slang</c>: where a batch's draws go, what it draws into, and where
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
/// What a batch is, as <c>GpuCulling/Cull.slang</c>'s <c>BATCH_FLAGS_*</c>: whether its draws go into the main view's
/// lists, the shadow views' and the views that light the world.
/// </summary>
[Flags]
internal enum BatchFlags : uint
{
    None = 0,

    /// <summary>
    /// It draws in the prepass, so its instances occlude and are culled by the depth pyramid.
    /// </summary>
    Prepass = 1u << 0,

    ShadowCaster = 1u << 1,

    /// <summary>
    /// It draws into the views of the other gems that draw the opaque surfaces, such as the sky occlusion's view from
    /// above.
    /// </summary>
    Reflective = 1u << 2,
}

/// <summary>
/// The twin of <c>ClusteredLight</c> in <c>ForwardRendering/Lights.slang</c>.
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
    public uint DecalIndex;
    public float Range;
}

/// <summary>
/// The twin of <c>DirectionalLight</c> in <c>ForwardRendering/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuDirectionalLight
{
    public Vector4 Color;
    public Vector3 DirectionToLight;
    public uint Flags;
    public float SoftShadowSize;
    public float ShadowDepthBias;
    public float ShadowNormalBias;
    public float CascadesOverlapProportion;
    public uint DepthTextureBaseIndex;
    public uint DecalIndex;
    public float SunDiskAngularSize;
    public float SunDiskIntensity;
}

/// <summary>
/// The twin of <c>Lights</c> in <c>ForwardRendering/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuLights
{
    public GpuDirectionalLight DirectionalLight;
    public Vector4 AmbientColor;

    /// <summary>
    /// The light that no occlusion takes away, for each channel (<see cref="ForwardRenderingSettings.AmbientFloor"/>).
    /// W is 0 for a light in nits, and 1 for a part of the light that the eye's adaptation shows as middle grey.
    /// </summary>
    public Vector4 AmbientFloor;
    public uint ClusterDimensionsX;
    public uint ClusterDimensionsY;
    public uint ClusterDimensionsZ;
    public uint ClusterCount;
    public Vector4 ClusterFactors;
    public uint DirectionalLightCount;
    public int SpotLightShadowmapOffset;
    public uint AmbientLightFlags;
    public uint RectLightCount;
    public uint ClusteredLights;
    public uint ClusterOffsetsAndCounts;
    public uint ClusterableObjectIndexLists;

    /// <summary>
    /// The auto exposure's buffer of the view, one float in stops (<see cref="ForwardRendering.AdaptedExposure"/>); 0
    /// for none, which counts as 0 stops. An ambient floor that follows the adaptation reads it.
    /// </summary>
    public uint AdaptedExposure;
}

/// <summary>
/// The twin of <c>ForwardConstants</c> in <c>ForwardRendering/Mesh.slang</c>: what each draw of a view reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct ForwardConstants
{
    public uint View;
    public uint Lights;
    public uint Scene;
    public uint DebugView;
    public uint Shadows;
    public uint AmbientOcclusion;
    public uint Environment;
    public uint TransmissionBackground;
    public uint TransmissionDepth;
    public uint TransmissionSampler;
    public uint FrameCount;

    /// <summary>
    /// The constants of the sky's occlusion, which a sky occlusion gem makes; 0 for none.
    /// </summary>
    public uint SkyOcclusion;

    /// <summary>
    /// The settings of the screen-space reflections, which a reflections gem makes; 0 for none.
    /// </summary>
    public uint Reflections;

    /// <summary>
    /// The contact shadows' mask of the view's directional light; 0 for none.
    /// </summary>
    public uint ContactShadows;

    /// <summary>
    /// The time of the app in seconds, which a failure flashes by.
    /// </summary>
    public float TimeSec;

    /// <summary>
    /// The slots of the view's lists of draws, <see cref="DrawLists.Slots"/>: the instance that each instance id of a
    /// draw draws.
    /// </summary>
    public uint InstanceSlots;

    /// <summary>
    /// The depth of the view's prepass, which the deferred lighting reads.
    /// </summary>
    public uint Depth;

    /// <summary>
    /// The normals of the view's prepass, with the instance's porous flag in the alpha.
    /// </summary>
    public uint Normals;

    /// <summary>
    /// The base colour and roughness of the view's prepass.
    /// </summary>
    public uint DeferredBase;

    /// <summary>
    /// The reflectance, metallic and occlusion of the view's prepass.
    /// </summary>
    public uint DeferredProperties;
}
