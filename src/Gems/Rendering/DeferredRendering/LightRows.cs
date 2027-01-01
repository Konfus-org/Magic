using System.Numerics;
using Magic.Graphics.Worlds;
using Magic.Resources.Components;

namespace Magic.DeferredRendering;

/// <summary>
/// Makes the rows of the world's point, spot and rect lights, as the shaders read them: a port of Bevy's light rows.
/// </summary>
/// <remarks>
/// <para>
/// The source is <c>prepare_lights</c> in <c>render/light.rs</c>
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/render/light.rs), Bevy v0.20.1, MIT or
/// Apache-2.0 (THIRD-PARTY-NOTICES.md).
/// </para>
/// <para>
/// Changes from the source: Magic's intensities are candela and lux, so no lumens are turned into candela; the shadow
/// biases are Bevy's defaults for each kind of light; the view of a light's casters starts at
/// <see cref="GpuLight.DefaultShadowMapNearZ"/>, 0.02 m, where Bevy's default is 0.1 m (its remarks give the reason);
/// and a rect light faces the +Z of its entity. A rect light casts a shadow, which Bevy's does not: that part of its
/// row is Magic's own.
/// </para>
/// </remarks>
internal static class LightRows
{
    // Bevy's PointLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS.
    private const float PointShadowDepthBias = 0.08f;
    private const float PointShadowNormalBias = 0.6f;

    // Bevy's SpotLight::DEFAULT_SHADOW_DEPTH_BIAS and DEFAULT_SHADOW_NORMAL_BIAS.
    private const float SpotShadowDepthBias = 0.02f;
    private const float SpotShadowNormalBias = 1.8f;

    private static readonly Quaternion _halfTurnAroundY = new(0, 1, 0, 0);

    /// <summary>
    /// Writes a row for each point, spot and rect light of <paramref name="world"/>, in that order, into
    /// <paramref name="rows"/>, which grows to hold them.
    /// </summary>
    /// <returns>The rows of the lights, which the next call with the same array writes again.</returns>
    public static ReadOnlyMemory<GpuLight> Fill(ref GpuLight[] rows, WorldFrame world, LightShadowSettings settings)
    {
        int count = world.PointLights.Length + world.SpotLights.Length + world.RectLights.Length;
        if (rows.Length < count)
            rows = new GpuLight[(int)BitOperations.RoundUpToPowerOf2((uint)count)];

        // Bevy's point_light_shadow_maps_count and spot_light_shadow_maps_count: only the first lights of each kind
        // that cast shadows have a map, so only they have the shadow flag. A rect light counts as a point light.
        int next = 0;
        int mapped = 0;
        foreach ((Transform transform, PointLight light) in world.PointLights)
        {
            rows[next] = CreatePointRow(transform, light);
            SetMapped(ref rows[next++], ref mapped, settings.MaxPointMaps);
        }

        int mappedSpots = 0;
        foreach ((Transform transform, SpotLight light) in world.SpotLights)
        {
            rows[next] = CreateSpotRow(transform, light);
            SetMapped(ref rows[next++], ref mappedSpots, settings.MaxSpotMaps);
        }

        foreach ((Transform transform, RectLight light) in world.RectLights)
        {
            rows[next] = CreateRectRow(transform, light);
            SetMapped(ref rows[next++], ref mapped, settings.MaxPointMaps);
        }

        return rows.AsMemory(0, count);
    }

    // Counts a light that casts shadows against the count of maps, and clears the shadow flag of a light past it.
    private static void SetMapped(ref GpuLight row, ref int mapped, int max)
    {
        if (!row.CastsShadows)
            return;

        if (mapped >= max)
            row.Flags &= ~GpuLight.ShadowsEnabled;
        else
            mapped++;
    }

    // The row of a point light.
    private static GpuLight CreatePointRow(in Transform transform, in PointLight light)
    {
        float range = light.Reach;
        // For point lights: the lower-right 2x2 values of the projection matrix [2][2] [2][3] [3][2] [3][3], of
        // Bevy's perspective_infinite_reverse(FRAC_PI_2, 1.0, shadow_map_near_z): a cube face's projection.
        Vector4 cubeFaceProjection = new(0, -1, GpuLight.DefaultShadowMapNearZ, 0);

        return new GpuLight
        {
            LightCustomData = cubeFaceProjection,
            // premultiply color by intensity
            ColorInverseSquareRange = new Vector4(
                new Vector3(light.Color.R, light.Color.G, light.Color.B) * light.Intensity,
                1 / (range * range)
            ),
            PositionRadius = new Vector4(transform.Position, light.Radius),
            Flags = light.IsShadowless ? 0 : GpuLight.ShadowsEnabled,
            ShadowDepthBias = PointShadowDepthBias,
            ShadowNormalBias = PointShadowNormalBias,
            ShadowMapNearZ = GpuLight.DefaultShadowMapNearZ,
            SpotLightTanAngle = 0,
            Range = range,
            SoftShadowSize = light.Radius,
        };
    }

    // The row of a spot light.
    private static GpuLight CreateSpotRow(in Transform transform, in SpotLight light)
    {
        float range = light.Reach;
        float outer = light.OuterAngle * (MathF.PI / 180);
        float inner = light.FadeAngle * (MathF.PI / 180);
        // The spot shines along the +Z of its entity.
        Vector3 lightDirection = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, transform.Rotation));
        uint flags = light.IsShadowless ? 0 : GpuLight.ShadowsEnabled;
        if (lightDirection.Y < 0)
            flags |= GpuLight.SpotLightYNegative;

        float cosOuter = MathF.Cos(outer);
        float spotScale = 1 / MathF.Max(MathF.Cos(inner) - cosOuter, 1e-4f);
        float spotOffset = -cosOuter * spotScale;

        return new GpuLight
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
            ShadowMapNearZ = GpuLight.DefaultShadowMapNearZ,
            SpotLightTanAngle = MathF.Tan(outer),
            Range = range,
            SoftShadowSize = light.Radius,
        };
    }

    // The row of a rect light.
    private static GpuLight CreateRectRow(in Transform transform, in RectLight light)
    {
        // The scale of the entity changes the size of the rectangle: Bevy's effective_width and effective_height.
        float effectiveWidth = light.Width * MathF.Abs(transform.Scale.X);
        float effectiveHeight = light.Height * MathF.Abs(transform.Scale.Y);

        // The rectangle is a Lambert emitter, so the light of each square metre of it is its candela over its area.
        // Bevy gets the same number from lumens / (width * height * PI). A rectangle with no area gives no light.
        float area = effectiveWidth * effectiveHeight;
        float luminance = area > 0 ? light.Intensity / area : 0;

        // Bevy's rectangle faces its -Z and Magic's faces the +Z of its entity, so the row holds the rotation of the
        // entity after a half turn around its Y.
        Quaternion rotation = transform.Rotation * _halfTurnAroundY;

        // Magic: the shadow comes from the center of the rectangle, as a point light's, so the row holds a point
        // light's biases and near z. Its soft edge is that of a disc with the area of the rectangle.
        float discRadius = MathF.Sqrt(area / MathF.PI);

        return new GpuLight
        {
            // For rect lights: the rotation
            LightCustomData = new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W),
            ColorInverseSquareRange = new Vector4(
                new Vector3(light.Color.R, light.Color.G, light.Color.B) * luminance,
                effectiveHeight
            ),
            PositionRadius = new Vector4(transform.Position, effectiveWidth),
            Flags = light.IsShadowless ? GpuLight.RectLight : GpuLight.RectLight | GpuLight.ShadowsEnabled,
            ShadowDepthBias = PointShadowDepthBias,
            ShadowNormalBias = PointShadowNormalBias,
            ShadowMapNearZ = GpuLight.DefaultShadowMapNearZ,
            SpotLightTanAngle = 0,
            Range = light.Reach,
            SoftShadowSize = discRadius,
        };
    }
}
