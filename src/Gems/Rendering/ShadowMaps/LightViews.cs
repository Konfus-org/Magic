using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Views;

namespace Magic.ShadowMaps;

/// <summary>
/// The views of the point and spot lights that cast shadows.
/// </summary>
/// <remarks>
/// A port of the shadow views of <c>prepare_lights</c> in Bevy's <c>crates/bevy_pbr/src/render/light.rs</c> (the cube
/// faces of <c>create_point_shadow_maps</c> and <c>create_spot_shadow_map</c>), with <c>spot_light_world_from_view</c>
/// and <c>spot_light_clip_from_view</c> of <c>crates/bevy_light/src/spot_light.rs</c> and <c>orthonormalize</c> of
/// <c>crates/bevy_render/src/maths.wesl</c> (its Rust twin in bevy_math), Bevy v0.20.1
/// (https://github.com/bevyengine/bevy), MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
/// Changes from the source:
/// <list type="bullet">
/// <item>The rotations of the cube faces (<c>CUBE_MAP_FACES</c> and <c>Transform::looking_at</c>) are
/// <see cref="CubeFaces"/> of Core, and the projection (<c>perspective_infinite_reverse</c>) is
/// <see cref="ViewMatrices.CreatePerspectiveInfiniteReverse"/>.</item>
/// <item>Magic is left-handed with +Z forward, and its vectors are rows. So a spot light's view looks along its
/// direction, not against it, and the matrices are the transposes of Bevy's.</item>
/// <item>A spot light's projection takes the outer angle as the renderer's light row has it, without Bevy's
/// clamp below 90 degrees, so that the map and the row's <c>spot_light_tan_angle</c> agree.</item>
/// </list>
/// </remarks>
internal static class LightViews
{
    /// <summary>
    /// Creates the view of one face of the cube of a point light, or of a rect light from its centre.
    /// </summary>
    /// <remarks>
    /// It ignores the rotation of the light, so the faces align with the axes, and its scale, so that it does not scale
    /// the light's radius and range.
    /// </remarks>
    public static (Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView) CreateCubeFaceView(Vector3 position, int face)
    {
        Matrix4x4 worldFromView = CubeFaces.GetRotation(face) with { Translation = position };
        Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

        return (
            viewFromWorld,
            ViewMatrices.CreatePerspectiveInfiniteReverse(MathF.PI / 2, 1, GpuLight.DefaultShadowMapNearZ)
        );
    }

    /// <summary>
    /// The view of a spot light: <c>spot_light_world_from_view</c> and <c>spot_light_clip_from_view</c>.
    /// </summary>
    public static (Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView) CreateSpotView(in GpuLight light)
    {
        // the matrix z_local is the direction that the spot shines in
        Matrix4x4 worldFromView = Orthonormalize(light.Direction) with
        {
            Translation = light.Position,
        };
        Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

        // spot light projection FOV is 2x the angle from spot light center to outer edge
        return (
            viewFromWorld,
            ViewMatrices.CreatePerspectiveInfiniteReverse(light.OuterAngle * 2, 1, GpuLight.DefaultShadowMapNearZ)
        );
    }

    // Bevy's orthonormalize: a rotation whose rows are an orthonormal basis with zBasis as
    // its z. Shadows.slang builds the same basis on the GPU.
    private static Matrix4x4 Orthonormalize(Vector3 zBasis)
    {
        float sign = MathF.CopySign(1, zBasis.Z);
        float a = -1 / (sign + zBasis.Z);
        float b = zBasis.X * zBasis.Y * a;
        Vector3 xBasis = new(1 + (sign * zBasis.X * zBasis.X * a), sign * b, -sign * zBasis.X);
        Vector3 yBasis = new(b, sign + (zBasis.Y * zBasis.Y * a), -zBasis.Y);

        return new Matrix4x4(
            xBasis.X,
            xBasis.Y,
            xBasis.Z,
            0,
            yBasis.X,
            yBasis.Y,
            yBasis.Z,
            0,
            zBasis.X,
            zBasis.Y,
            zBasis.Z,
            0,
            0,
            0,
            0,
            1
        );
    }
}
