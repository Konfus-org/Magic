using System.Numerics;
using Magic.Ecs.Components;

namespace Magic.Graphics;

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
    // Bevy's PointLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS.
    private const float PointShadowDepthBias = 0.08f;
    private const float PointShadowNormalBias = 0.6f;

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

    /// <summary>
    /// The row of a point light, and the light as the other gems see it.
    /// </summary>
    public static (GpuClusteredLight Row, SceneLight Light) ToPoint(in Transform transform, in PointLight light)
    {
        bool castsShadows = !light.IsShadowless;
        float range = light.Reach;
        // For point lights: the lower-right 2x2 values of the projection matrix [2][2] [2][3] [3][2] [3][3], of
        // Bevy's perspective_infinite_reverse(FRAC_PI_2, 1.0, shadow_map_near_z): a cube face's projection.
        Vector4 cubeFaceProjection = new(0, -1, SceneLight.ShadowMapNearZ, 0);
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
            ShadowMapNearZ = SceneLight.ShadowMapNearZ,
            SpotLightTanAngle = 0,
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
        uint flags = castsShadows ? ShadowsEnabled : 0;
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
            ShadowMapNearZ = SceneLight.ShadowMapNearZ,
            SpotLightTanAngle = MathF.Tan(outer),
            SoftShadowSize = light.Radius,
        };

        return (row, new SceneLight(transform.Position, lightDirection, range, outer, castsShadows));
    }

    /// <summary>
    /// The light that the brightest directional light gives the ground, in lux: its luminance on a level surface, 0
    /// for a light under the horizon. By day it is the sun's, and once the sun's falls under the moon's, the moon's.
    /// </summary>
    public static float GetWorldIlluminance(ReadOnlySpan<(Transform Transform, DirectionalLight Light)> lights)
    {
        float brightest = 0;
        foreach ((Transform transform, DirectionalLight light) in lights)
        {
            // The light shines along +Z, so the sine of its elevation is the Y of -Z.
            float elevation = -Vector3.Transform(Vector3.UnitZ, transform.Rotation).Y;
            float luminance = (0.2126f * light.Color.R) + (0.7152f * light.Color.G) + (0.0722f * light.Color.B);
            brightest = MathF.Max(brightest, luminance * light.Intensity * elevation);
        }

        return brightest;
    }

    /// <summary>
    /// The directional light that lights the world, as <see cref="DirectionalLight"/> picks it: the sun while it is
    /// less than 8 degrees under the horizon, else the moon while it is above, else the first light.
    /// </summary>
    public static SceneSun? PickSun(ReadOnlySpan<(Transform Transform, DirectionalLight Light)> lights)
    {
        int sun = -1;
        int moon = -1;
        int first = -1;
        for (int i = 0; i < lights.Length; i++)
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

        int picked = first;
        if (sun >= 0)
            picked = sun;
        else if (moon >= 0)
            picked = moon;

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
            DirectionalShadowDepthBias,
            DirectionalShadowNormalBias
        );
    }
}
