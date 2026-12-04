using System.Numerics;
using Magic.ForwardRendering;

namespace Magic.ShadowMaps;

/// <summary>
/// The views of the point and spot lights that cast shadows: a port of the shadow views of <c>prepare_lights</c> in
/// Bevy's <c>crates/bevy_pbr/src/render/light.rs</c> (the cube faces of <c>create_point_shadow_maps</c> and
/// <c>create_spot_shadow_map</c>), with <c>CUBE_MAP_FACES</c> of <c>crates/bevy_camera/src/primitives.rs</c>,
/// <c>spot_light_world_from_view</c> and <c>spot_light_clip_from_view</c> of
/// <c>crates/bevy_light/src/spot_light.rs</c>, <c>orthonormalize</c> of <c>crates/bevy_render/src/maths.wesl</c> (its
/// Rust twin in bevy_math), <c>Transform::looking_at</c> and <c>perspective_infinite_reverse</c>, Bevy v0.20.1, MIT or
/// Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// Changes from the source:
/// <list type="bullet">
/// <item>Magic is left-handed with +Z forward, and its vectors are rows. So the cube faces' targets and ups have z
/// turned around, which makes Bevy's "+z (with left-handed conventions)" face Magic's +Z; a face's right is
/// up x forward; a spot light's view looks along its direction, not against it; and the matrices are the transposes of
/// Bevy's.</item>
/// <item>A spot light's projection takes the outer angle as the forward renderer's light row has it, without Bevy's
/// clamp below 90 degrees, so that the map and the row's <c>spot_light_tan_angle</c> agree.</item>
/// </list>
/// </remarks>
internal static class LightViews
{
    public const int CubeFaceCount = 6;

    /// <summary>
    /// The metres from a point or spot light at which its shadow maps start, which the forward renderer's light rows
    /// also hold. What is nearer to the light casts no shadow.
    /// </summary>
    /// <remarks>
    /// Bevy's <c>PointLight::DEFAULT_SHADOW_MAP_NEAR_Z</c> is 0.1. At 0.1 m, the body of a lantern around its own light
    /// cast no shadow, and the parts of it that were farther cast thin pieces of one. The maps hold 32-bit depth with
    /// the far plane at 0, so the nearer start costs no precision that shows.
    /// </remarks>
    public const float ShadowMapNearZ = 0.02f;

    /// <summary>
    /// The target and the up of each face of a cube, in the order of a cube's faces: +X, -X, +Y, -Y, +Z, -Z.
    /// </summary>
    private static readonly (Vector3 Target, Vector3 Up)[] _cubeMapFaces =
    [
        (Vector3.UnitX, Vector3.UnitY),
        (-Vector3.UnitX, Vector3.UnitY),
        (Vector3.UnitY, -Vector3.UnitZ),
        (-Vector3.UnitY, Vector3.UnitZ),
        (Vector3.UnitZ, Vector3.UnitY),
        (-Vector3.UnitZ, Vector3.UnitY),
    ];

    /// <summary>
    /// The view of one face of a point light's cube. Its rotation ignores the light's, so the faces align with the axes,
    /// and its scale, so that it does not scale the light's radius and range.
    /// </summary>
    public static (Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView) CreateCubeFaceView(Vector3 position, int face)
    {
        (Vector3 target, Vector3 up) = _cubeMapFaces[face];
        Matrix4x4 worldFromView = LookTo(target, up) with { Translation = position };
        Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

        return (viewFromWorld, CreatePerspectiveInfiniteReverse(MathF.PI / 2, 1, ShadowMapNearZ));
    }

    /// <summary>
    /// The view of a spot light: <c>spot_light_world_from_view</c> and <c>spot_light_clip_from_view</c>.
    /// </summary>
    public static (Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView) CreateSpotView(in SceneLight light)
    {
        // the matrix z_local is the direction that the spot shines in
        Matrix4x4 worldFromView = Orthonormalize(light.Direction) with
        {
            Translation = light.Position,
        };
        Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

        // spot light projection FOV is 2x the angle from spot light center to outer edge
        return (viewFromWorld, CreatePerspectiveInfiniteReverse(light.OuterAngle * 2, 1, ShadowMapNearZ));
    }

    /// <summary>
    /// Bevy's <c>orthonormalize</c>: a rotation whose rows are an orthonormal basis with <paramref name="zBasis"/> as
    /// its z. Shadows.slang builds the same basis on the GPU.
    /// </summary>
    public static Matrix4x4 Orthonormalize(Vector3 zBasis)
    {
        float sign = MathF.CopySign(1, zBasis.Z);
        float a = -1 / (sign + zBasis.Z);
        float b = zBasis.X * zBasis.Y * a;
        Vector3 xBasis = new(1 + (sign * zBasis.X * zBasis.X * a), sign * b, -sign * zBasis.X);
        Vector3 yBasis = new(b, sign + (zBasis.Y * zBasis.Y * a), -zBasis.Y);

        return CreateRotation(xBasis, yBasis, zBasis);
    }

    /// <summary>
    /// Bevy's <c>perspective_infinite_reverse_rh</c> in Magic's left-handed space: depth is 1 at the near plane and 0 at
    /// infinity.
    /// </summary>
    private static Matrix4x4 CreatePerspectiveInfiniteReverse(float fovYRadians, float aspectRatio, float zNear)
    {
        float f = 1 / MathF.Tan(0.5f * fovYRadians);

        return new Matrix4x4(f / aspectRatio, 0, 0, 0, 0, f, 0, 0, 0, 0, 0, 1, 0, 0, zNear, 0);
    }

    /// <summary>
    /// Bevy's <c>Transform::looking_to</c> from the origin: the rotation of a camera that looks along
    /// <paramref name="direction"/> with <paramref name="up"/> up.
    /// </summary>
    private static Matrix4x4 LookTo(Vector3 direction, Vector3 up)
    {
        Vector3 forward = Vector3.Normalize(direction);
        Vector3 right = Vector3.Normalize(Vector3.Cross(up, forward));

        return CreateRotation(right, Vector3.Cross(forward, right), forward);
    }

    private static Matrix4x4 CreateRotation(Vector3 x, Vector3 y, Vector3 z) =>
        new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
}
