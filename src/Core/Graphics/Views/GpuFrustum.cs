using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Views;

/// <summary>
/// Six planes of a frustum, each as its normal into the frustum and its distance: the twin of <c>GpuFrustum</c> in
/// <c>DeferredRendering/Culling/Cull.slang</c>.
/// </summary>
/// <remarks>
/// A shader reads them as six <c>float4</c> in this order. Sources of the methods named for Bevy, all Bevy v0.20.1:
/// <c>ViewFrustum</c> (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_shape/src/view_frustum.rs),
/// <c>HalfSpace</c> (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_shape/src/half_space.rs) and
/// <c>Frustum</c> (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_camera/src/primitives.rs).
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuFrustum
{
    public Vector4 Left;

    public Vector4 Right;

    public Vector4 Bottom;

    public Vector4 Top;

    public Vector4 Near;

    public Vector4 Far;

    /// <summary>
    /// Bevy's <c>ViewFrustum::from_clip_from_world</c>: the six half-spaces of <paramref name="clipFromWorld"/>, each
    /// facing in, with reversed depth.
    /// </summary>
    /// <remarks>
    /// An orthographic view has a far plane. A perspective view with no far plane has one that holds every point, (0,
    /// 0, 0, 1).
    /// </remarks>
    public static GpuFrustum FromClipFromWorld(in Matrix4x4 clipFromWorld)
    {
        // With row vectors, the clip coordinates are the dot products with the columns. Source: Gil Gribb and Klaus
        // Hartmann, "Fast Extraction of Viewing Frustum Planes from the World-View-Projection Matrix", 2001
        // (https://www.gamedevs.org/uploads/fast-extraction-viewing-frustum-planes-from-world-view-projection-matrix.pdf).
        Vector4 x = new(clipFromWorld.M11, clipFromWorld.M21, clipFromWorld.M31, clipFromWorld.M41);
        Vector4 y = new(clipFromWorld.M12, clipFromWorld.M22, clipFromWorld.M32, clipFromWorld.M42);
        Vector4 z = new(clipFromWorld.M13, clipFromWorld.M23, clipFromWorld.M33, clipFromWorld.M43);
        Vector4 w = new(clipFromWorld.M14, clipFromWorld.M24, clipFromWorld.M34, clipFromWorld.M44);
        Vector3 far = new(z.X, z.Y, z.Z);

        // Reversed depth: the near plane holds z <= w and the far plane z >= 0.
        return new GpuFrustum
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
    /// Bevy's <c>Frustum::intersects_sphere</c> with the far plane: whether the sphere at <paramref name="center"/>
    /// meets this frustum.
    /// </summary>
    /// <remarks>
    /// It is out when it is wholly behind one plane.
    /// </remarks>
    public readonly bool IntersectsSphere(Vector3 center, float radius)
    {
        foreach (Vector4 plane in AsSpan())
        {
            if (Vector3.Dot(new Vector3(plane.X, plane.Y, plane.Z), center) + plane.W + radius <= 0)
                return false;
        }

        return true;
    }

    /// <summary>
    /// This frustum without its near plane, as Bevy tests the casters of a directional light's cascade with
    /// <c>intersects_obb(aabb, world_from_local, false, true)</c>: a caster between the light and the near plane casts.
    /// </summary>
    public readonly GpuFrustum WithoutNear() => this with { Near = new Vector4(0, 0, 0, 1) };

    /// <summary>
    /// Bevy's <c>ViewFrustum::from_clip_from_world_custom_far</c>: this frustum, which ends <paramref name="far"/>
    /// metres in front of the view of <paramref name="viewFromWorld"/>.
    /// </summary>
    public readonly GpuFrustum WithFar(in Matrix4x4 viewFromWorld, float far)
    {
        // The view's z is the distance in front of it: the half-space holds far - z >= 0.
        Vector4 forward = new(viewFromWorld.M13, viewFromWorld.M23, viewFromWorld.M33, viewFromWorld.M43);

        return this with
        {
            Far = ToHalfSpace(new Vector4(-forward.X, -forward.Y, -forward.Z, far - forward.W)),
        };
    }

    // Bevy's HalfSpace::new: the plane scaled so that its normal has a length of 1.
    private static Vector4 ToHalfSpace(Vector4 plane) => plane / new Vector3(plane.X, plane.Y, plane.Z).Length();
}
