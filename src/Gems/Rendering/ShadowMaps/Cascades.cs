using System.Numerics;
using Magic.ForwardRendering;

namespace Magic.ShadowMaps;

/// <summary>
/// One cascade of the directional light's shadow: Bevy's <c>Cascade</c>.
/// </summary>
/// <param name="CascadeFromWorld">The world to the cascade's view, whose origin is the centre of its near plane.</param>
/// <param name="ClipFromCascade">The orthographic projection of the cascade.</param>
/// <param name="ClipFromWorld">The world to the cascade's clip space.</param>
/// <param name="TexelSize">Metres across a texel of the cascade's map.</param>
internal readonly record struct Cascade(
    Matrix4x4 CascadeFromWorld,
    Matrix4x4 ClipFromCascade,
    Matrix4x4 ClipFromWorld,
    float TexelSize
);

/// <summary>
/// The cascades of the directional light's shadow for a view: a port of <c>calculate_cascade_bounds</c>,
/// <c>build_directional_light_cascades</c> and <c>calculate_cascade</c> of Bevy's
/// <c>crates/bevy_light/src/cascade.rs</c>, with <c>PerspectiveProjection::get_frustum_corners</c> of
/// <c>crates/bevy_camera/src/projection.rs</c>, Bevy v0.20.1, MIT or Apache-2.0, used under MIT
/// (THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// Changes from the source:
/// <list type="bullet">
/// <item>Magic is left-handed with +Z forward, and its vectors are rows. So the frustum corners take positive view
/// depths, the light looks along its +Z, the near plane of a cascade is its smallest light-space z (Bevy's largest), and
/// the projection turns z around to keep the depth reversed. The matrices are the transposes of Bevy's.</item>
/// <item>The light's rotation is the orthonormal basis of the direction that it shines in, as Magic's sun is a
/// direction alone. It is orthogonal and has no translation, as Bevy asks of it.</item>
/// <item>A cascade keeps its <c>cascade_from_world</c> in place of its <c>world_from_cascade</c>, which the view row
/// inverts.</item>
/// <item>The near plane moves towards the light by as far as a receiver's biases can move it, and one texel more, so
/// that a receiver on it never gets in front of a caster that clamps to it.</item>
/// <item>The near plane also moves towards the light by the caster reach, as Godot's <c>pancake_size</c> in
/// <c>_light_instance_setup_directional_shadow</c> of <c>servers/rendering/renderer_scene_cull.cpp</c> (Godot
/// 4.5-stable, MIT), so that a caster within that reach keeps its own depth, which the soft shadow reads.</item>
/// <item>Bevy's config checks with asserts; here the count of cascades is clamped to
/// <see cref="MaxCascades"/>, as Bevy's <c>prepare_lights</c> takes no more.</item>
/// </list>
/// </remarks>
internal static class Cascades
{
    /// <summary>
    /// Bevy's <c>MAX_CASCADES_PER_LIGHT</c>, as the forward renderer's <c>Lights</c> holds them.
    /// </summary>
    public const int MaxCascades = 4;

    /// <summary>
    /// The proportion of overlap each cascade has with the previous cascade: Bevy's default, which the forward renderer
    /// also puts in its <c>Lights</c>.
    /// </summary>
    public const float OverlapProportion = 0.2f;

    /// <summary>
    /// Bevy's <c>calculate_cascade_bounds</c>: the far bound of each cascade, from <paramref name="nearestBound"/> to
    /// <paramref name="shadowMaximumDistance"/>, each the same factor farther.
    /// </summary>
    public static void CalculateCascadeBounds(Span<float> bounds, float nearestBound, float shadowMaximumDistance)
    {
        if (bounds.Length == 1)
        {
            bounds[0] = shadowMaximumDistance;

            return;
        }

        float factor = MathF.Pow(shadowMaximumDistance / nearestBound, 1f / (bounds.Length - 1));
        for (int i = 0; i < bounds.Length; i++)
        {
            bounds[i] = nearestBound * MathF.Pow(factor, i);
        }
    }

    /// <summary>
    /// Bevy's <c>build_directional_light_cascades</c> for one light and one view: a cascade for each of
    /// <paramref name="bounds"/>. The light's depth bias in metres, its normal bias in texels and the caster reach in
    /// metres move each near plane towards the light.
    /// </summary>
    public static void Build(
        Span<Cascade> cascades,
        ReadOnlySpan<float> bounds,
        float minimumDistance,
        ReadOnlySpan<int> cascadeTextureSizes,
        Vector3 directionToLight,
        in ViewMatrices view,
        float aspectRatio,
        float depthBias,
        float normalBias,
        float casterReach
    )
    {
        // It is very important to the numerical and thus visual stability of shadows that
        // `world_from_light` has orthogonal upper-left 3x3 and zero translation.
        Matrix4x4 worldFromLight = LightViews.Orthonormalize(-directionToLight);
        // The transpose is the inverse for orthogonal matrices.
        Matrix4x4 lightFromWorld = Matrix4x4.Transpose(worldFromLight);
        Matrix4x4 lightViewFromCamera = view.WorldFromView * lightFromWorld;
        float overlapFactor = 1 - OverlapProportion;
        float tanHalfFov = MathF.Tan(view.VerticalFieldOfView / 2);
        Span<Vector3> corners = stackalloc Vector3[8];
        for (int i = 0; i < bounds.Length; i++)
        {
            float nearBound = i == 0 ? minimumDistance : overlapFactor * bounds[i - 1];
            GetFrustumCorners(corners, tanHalfFov, aspectRatio, nearBound, bounds[i]);
            cascades[i] = CalculateCascade(
                corners,
                cascadeTextureSizes[i],
                lightFromWorld,
                lightViewFromCamera,
                depthBias,
                normalBias,
                casterReach
            );
        }
    }

    /// <summary>
    /// Bevy's <c>PerspectiveProjection::get_frustum_corners</c>: the corners of the view's frustum between two depths,
    /// in the view's space.
    /// </summary>
    private static void GetFrustumCorners(
        Span<Vector3> corners,
        float tanHalfFov,
        float aspectRatio,
        float zNear,
        float zFar
    )
    {
        float a = zNear * tanHalfFov;
        float b = zFar * tanHalfFov;
        // NOTE: These vertices are in the specific order required by [`calculate_cascade`].
        corners[0] = new Vector3(a * aspectRatio, -a, zNear); // bottom right
        corners[1] = new Vector3(a * aspectRatio, a, zNear); // top right
        corners[2] = new Vector3(-a * aspectRatio, a, zNear); // top left
        corners[3] = new Vector3(-a * aspectRatio, -a, zNear); // bottom left
        corners[4] = new Vector3(b * aspectRatio, -b, zFar); // bottom right
        corners[5] = new Vector3(b * aspectRatio, b, zFar); // top right
        corners[6] = new Vector3(-b * aspectRatio, b, zFar); // top left
        corners[7] = new Vector3(-b * aspectRatio, -b, zFar); // bottom left
    }

    /// <summary>
    /// Bevy's <c>calculate_cascade</c>: the cascade for the frustum defined by <paramref name="frustumCorners"/>.
    /// </summary>
    /// <remarks>
    /// The corner vertices should be specified in the following order: first the bottom right, top right, top left,
    /// bottom left for the near plane, then similar for the far plane. See this
    /// <see href="https://developer.download.nvidia.com/SDK/10.5/opengl/src/cascaded_shadow_maps/doc/cascaded_shadow_maps.pdf">reference</see>
    /// for more details.
    /// </remarks>
    private static Cascade CalculateCascade(
        ReadOnlySpan<Vector3> frustumCorners,
        float cascadeTextureSize,
        in Matrix4x4 lightFromWorld,
        in Matrix4x4 lightFromCamera,
        float depthBias,
        float normalBias,
        float casterReach
    )
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 cornerCameraView in frustumCorners)
        {
            Vector3 cornerLightView = Vector3.Transform(cornerCameraView, lightFromCamera);
            min = Vector3.Min(min, cornerLightView);
            max = Vector3.Max(max, cornerLightView);
        }

        // NOTE: Use the larger of the frustum slice far plane diagonal and body diagonal lengths as this
        //       will be the maximum possible projection size. Use the ceiling to get an integer which is
        //       very important for floating point stability later. It is also important that these are
        //       calculated using the original camera space corner positions for floating point precision
        //       as even though the lengths using corner_light_view above should be the same, precision can
        //       introduce small but significant differences.
        // NOTE: The size remains the same unless the view frustum or cascade configuration is modified.
        float bodyDiagonal = (frustumCorners[0] - frustumCorners[6]).LengthSquared();
        float farPlaneDiagonal = (frustumCorners[4] - frustumCorners[6]).LengthSquared();
        float cascadeDiameter = MathF.Ceiling(MathF.Sqrt(MathF.Max(bodyDiagonal, farPlaneDiagonal)));

        // NOTE: If we ensure that cascade_texture_size is a power of 2, then as we made cascade_diameter an
        //       integer, cascade_texel_size is then an integer multiple of a power of 2 and can be
        //       exactly represented in a floating point value.
        float cascadeTexelSize = cascadeDiameter / cascadeTextureSize;
        // The near plane goes towards the light by as far as a receiver's biases can move it, and one texel more, as
        // ShadowMaps/SetupCascades.slang's write_cascade does: a receiver on the near plane that its biases move in front
        // of a caster clamped to that plane reads as lit.
        float normalReach = ((normalBias * MathF.Sqrt(2)) + 1) * cascadeTexelSize;
        float nearZ = min.Z - depthBias - normalReach - casterReach;
        // NOTE: For shadow stability it is very important that the near_plane_center is at integer
        //       multiples of the texel size to be exactly representable in a floating point value.
        Vector3 nearPlaneCenter = new(
            MathF.Floor(0.5f * (min.X + max.X) / cascadeTexelSize) * cascadeTexelSize,
            MathF.Floor(0.5f * (min.Y + max.Y) / cascadeTexelSize) * cascadeTexelSize,
            // NOTE: nearZ is the near plane, as the light looks along its +Z
            nearZ
        );

        // It is critical for `cascade_from_world` to be stable. So rather than forming `world_from_cascade`
        // and inverting it, which risks instability due to numerical precision, we directly form
        // `cascade_from_world` as the reference material suggests.
        Matrix4x4 cascadeFromWorld = lightFromWorld with
        {
            M41 = -nearPlaneCenter.X,
            M42 = -nearPlaneCenter.Y,
            M43 = -nearPlaneCenter.Z,
        };

        // Left-handed orthographic projection, centered at `near_plane_center`.
        // NOTE: This is different from the reference material, as we use reverse Z: 1 at the near plane, 0 at the far.
        // The far plane goes away from the light by as far as the normal bias can move a receiver that faces away
        // from it, and one texel more, so that each receiver's depth stays above 0: the soft shadows divide by it.
        float farZ = max.Z + normalReach;
        float r = 1 / (farZ - nearZ);
        Matrix4x4 clipFromCascade = new(
            2 / cascadeDiameter,
            0,
            0,
            0,
            0,
            2 / cascadeDiameter,
            0,
            0,
            0,
            0,
            -r,
            0,
            0,
            0,
            1,
            1
        );

        return new Cascade(cascadeFromWorld, clipFromCascade, cascadeFromWorld * clipFromCascade, cascadeTexelSize);
    }
}
