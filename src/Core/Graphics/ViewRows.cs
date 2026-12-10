using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics;

// The rows of a view and of its lights that the shaders read, the twins of the structs of Scene/View.slang and
// Scene/Lights.slang: scalar layout, matrices row-major.

/// <summary>
/// The twin of <c>GpuView</c> in <c>Scene/View.slang</c>.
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
/// The matrices of a view, with row vectors as System.Numerics has them. The projection is reversed and has no far
/// plane.
/// </summary>
/// <param name="ViewFromWorld">The world to the camera, which looks along its +Z.</param>
/// <param name="WorldFromView">The camera to the world.</param>
/// <param name="ClipFromView">The projection, without the jitter.</param>
/// <param name="ClipFromWorld">The world to the clip space, without the jitter.</param>
/// <param name="Position">The camera's position in the world.</param>
/// <param name="Near">Metres from the camera to its near plane.</param>
/// <param name="VerticalFieldOfView">The vertical field of view, in radians.</param>
/// <param name="Jitter">The sub-pixel offset of this frame's projection, in pixels.</param>
public readonly record struct ViewMatrices(
    Matrix4x4 ViewFromWorld,
    Matrix4x4 WorldFromView,
    Matrix4x4 ClipFromView,
    Matrix4x4 ClipFromWorld,
    Vector3 Position,
    float Near,
    float VerticalFieldOfView,
    Vector2 Jitter
);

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
/// The twin of <c>DirectionalLight</c> in <c>Scene/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuDirectionalLight
{
    public Vector4 Color;
    public Vector3 DirectionToLight;
    public uint Flags;
    public float SoftShadowSize;
    public float ShadowDepthBias;
    public float ShadowNormalBias;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
    public uint Pad3;

    /// <summary>
    /// The row of the directional light, without the views of its shadow, which a gem adds.
    /// </summary>
    public static GpuDirectionalLight From(in SceneSun sun) =>
        new()
        {
            // premultiply color by illuminance
            Color = new Vector4(sun.Illuminance, 1),
            // direction is negated to be ready for N.L
            DirectionToLight = sun.DirectionToLight,
            Flags = 0,
            ShadowDepthBias = sun.ShadowDepthBias,
            ShadowNormalBias = sun.ShadowNormalBias,
            // Metres of penumbra radius for each metre from the caster to the receiver, as Godot's softshadow_angle:
            // the tangent of half the disc's angle, as the penumbra is as wide as the whole disc is.
            SoftShadowSize = MathF.Tan(sun.AngularSize / 2),
        };
}

/// <summary>
/// The twin of <c>Lights</c> in <c>Scene/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuLights
{
    public GpuDirectionalLight DirectionalLight;
    public Vector4 AmbientColor;

    /// <summary>
    /// The light that no occlusion takes away, for each channel, as the renderer sets it.
    /// W is 0 for a light in nits, and 1 for a part of the light that the eye's adaptation shows as middle grey.
    /// </summary>
    public Vector4 AmbientFloor;
    public uint ClusterDimensionsX;
    public uint ClusterDimensionsY;
    public uint ClusterDimensionsZ;
    public uint ClusterCount;
    public Vector4 ClusterFactors;
    public uint DirectionalLightCount;
    public uint ClusteredLights;
    public uint ClusterOffsetsAndCounts;
    public uint ClusterableObjectIndexLists;

    /// <summary>
    /// The auto exposure's buffer of the view, one float in stops (<c>AdaptedExposure</c>); 0
    /// for none, which counts as 0 stops. An ambient floor that follows the adaptation reads it.
    /// </summary>
    public uint AdaptedExposure;
}
