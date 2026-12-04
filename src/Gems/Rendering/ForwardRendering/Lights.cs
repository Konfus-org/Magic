using System.Numerics;
using Magic.Ecs.Components;

namespace Magic.ForwardRendering;

/// <summary>
/// The lights of the world as the shaders read them: a port of the light rows of Bevy's
/// <c>crates/bevy_pbr/src/render/light.rs</c> (<c>prepare_lights</c>), Bevy v0.20.1, MIT or Apache-2.0
/// (THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// Changes from the source: Magic's intensities are candela and lux, so no lumens are turned into candela; and the
/// shadow biases are Bevy's defaults for each kind of light.
/// </remarks>
internal static class Lights
{
    // Bevy's PointLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS, and the near distance of the shadow
    // gem's maps (LightViews.ShadowMapNearZ), which is nearer than Bevy's 0.1.
    private const float PointShadowDepthBias = 0.08f;
    private const float PointShadowNormalBias = 0.6f;
    private const float PointShadowMapNearZ = 0.02f;

    // Bevy's SpotLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS.
    private const float SpotShadowDepthBias = 0.02f;
    private const float SpotShadowNormalBias = 1.8f;

    // Bevy's DirectionalLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS.
    private const float DirectionalShadowDepthBias = 0.02f;
    private const float DirectionalShadowNormalBias = 1.8f;

    // The sun's angular size as seen from the Earth, in radians, as Bevy's SUN_ANGULAR_SIZE.
    private const float SunAngularSize = 0.00930842f;

    private const uint ShadowsEnabled = 1u << 0;
    private const uint SpotLightYNegative = 1u << 1;
    private const uint SpotLight = 1u << 5;

    /// <summary>
    /// The row of a point light, and the light as the other gems see it.
    /// </summary>
    public static (GpuClusteredLight Row, SceneLight Light) ToPoint(in Transform transform, in PointLight light)
    {
        bool castsShadows = !light.IsShadowless;
        float range = light.Reach;
        // For point lights: the lower-right 2x2 values of the projection matrix [2][2] [2][3] [3][2] [3][3], of
        // Bevy's perspective_infinite_reverse(FRAC_PI_2, 1.0, shadow_map_near_z): a cube face's projection.
        Vector4 cubeFaceProjection = new(0, -1, PointShadowMapNearZ, 0);
        GpuClusteredLight row = new()
        {
            LightCustomData = cubeFaceProjection,
            // premultiply color by intensity
            ColorInverseSquareRange = new Vector4(
                new Vector3(light.Color.R, light.Color.G, light.Color.B) * light.Intensity,
                1 / (range * range)
            ),
            PositionRadius = new Vector4(transform.Position, light.Radius),
            Flags = castsShadows ? ShadowsEnabled : 0,
            ShadowDepthBias = PointShadowDepthBias,
            ShadowNormalBias = PointShadowNormalBias,
            ShadowMapNearZ = PointShadowMapNearZ,
            SpotLightTanAngle = 0,
            DecalIndex = uint.MaxValue,
            Range = range,
            SoftShadowSize = light.Radius,
        };

        return (row, new SceneLight(transform.Position, Vector3.Zero, range, 0, castsShadows));
    }

    /// <summary>
    /// The row of a spot light, and the light as the other gems see it.
    /// </summary>
    public static (GpuClusteredLight Row, SceneLight Light) ToSpot(in Transform transform, in SpotLight light)
    {
        bool castsShadows = !light.IsShadowless;
        float range = light.Reach;
        float outer = light.OuterAngle * (MathF.PI / 180);
        float inner = light.FadeAngle * (MathF.PI / 180);
        // The spot shines along the +Z of its entity.
        Vector3 lightDirection = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, transform.Rotation));
        uint flags = SpotLight | (castsShadows ? ShadowsEnabled : 0);
        if (lightDirection.Y < 0)
            flags |= SpotLightYNegative;

        float cosOuter = MathF.Cos(outer);
        float spotScale = 1 / MathF.Max(MathF.Cos(inner) - cosOuter, 1e-4f);
        float spotOffset = -cosOuter * spotScale;
        GpuClusteredLight row = new()
        {
            // For spot lights: the direction (x,z), spot_scale and spot_offset
            LightCustomData = new Vector4(lightDirection.X, lightDirection.Z, spotScale, spotOffset),
            ColorInverseSquareRange = new Vector4(
                new Vector3(light.Color.R, light.Color.G, light.Color.B) * light.Intensity,
                1 / (range * range)
            ),
            PositionRadius = new Vector4(transform.Position, light.Radius),
            Flags = flags,
            ShadowDepthBias = SpotShadowDepthBias,
            ShadowNormalBias = SpotShadowNormalBias,
            ShadowMapNearZ = PointShadowMapNearZ,
            SpotLightTanAngle = MathF.Tan(outer),
            DecalIndex = uint.MaxValue,
            Range = range,
            SoftShadowSize = light.Radius,
        };

        return (row, new SceneLight(transform.Position, lightDirection, range, outer, castsShadows));
    }

    /// <summary>
    /// The directional light that lights the world, as <see cref="DirectionalLight"/> picks it: the sun while it is
    /// less than 8 degrees under the horizon, else the moon while it is above, else the first light.
    /// </summary>
    public static SceneSun? PickSun(List<(Transform Transform, DirectionalLight Light)> lights)
    {
        int sun = -1;
        int moon = -1;
        int first = -1;
        for (int i = 0; i < lights.Count; i++)
        {
            (Transform transform, DirectionalLight light) = lights[i];
            float elevation = -Vector3.Transform(Vector3.UnitZ, transform.Rotation).Y;
            if (light.Mode == DirectionalLightMode.Sun && sun < 0 && elevation > -MathF.Sin(8 * MathF.PI / 180))
                sun = i;
            else if (light.Mode == DirectionalLightMode.Moon && moon < 0 && elevation > 0)
                moon = i;
            else if (light.Mode == DirectionalLightMode.Default && first < 0)
                first = i;
        }

        int picked =
            sun >= 0 ? sun
            : moon >= 0 ? moon
            : first;
        if (picked < 0)
            return null;

        (Transform t, DirectionalLight l) = lights[picked];
        // The light shines along +Z, so the direction to it is -Z.
        Vector3 toLight = Vector3.Normalize(-Vector3.Transform(Vector3.UnitZ, t.Rotation));
        Vector3 illuminance = new Vector3(l.Color.R, l.Color.G, l.Color.B) * l.Intensity;
        // Below the horizon, the light reaches the ground through no part of the sky.
        if (toLight.Y < 0)
            illuminance = Vector3.Zero;

        return new SceneSun(
            toLight,
            illuminance,
            SunAngularSize * t.Scale.X,
            l.Mode,
            true,
            DirectionalShadowDepthBias,
            DirectionalShadowNormalBias
        );
    }

    /// <summary>
    /// The row of the directional light, without its cascades, which the shadow gem adds.
    /// </summary>
    public static GpuDirectionalLight ToDirectional(in SceneSun sun) =>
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
            SunDiskAngularSize = sun.AngularSize,
            SunDiskIntensity = 1,
            DecalIndex = uint.MaxValue,
        };
}
