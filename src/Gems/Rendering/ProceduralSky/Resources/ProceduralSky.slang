// The sky of Godot's ProceduralSkyMaterial: a port of the sky() function of the shader that
// ProceduralSkyMaterial::_update_shader writes, in scene/resources/3d/sky_material.cpp of Godot, commit 7c97c297, MIT
// (THIRD-PARTY-NOTICES.md). A Sky material names this module as its shader. Its params are read on the CPU
// (Renderer.cs), which computes Godot's uniforms from them as Godot's setters do.
//
// Changes from the source:
// - The light is in nits. Godot's physical light units multiply the sky by the environment's background intensity, in
//   nits; luminance_multiplier is that intensity times the Sky component's brightness (Renderer.cs). exposure is
//   Godot's exposure uniform, the material's energyMultiplier.
// - The sky darkens with the light that lights the world: luminance_multiplier also holds the part of the full sun's
//   light that the world's directional light gives (Renderer.cs). Godot's sky has no day and night of its own.
// - One light, LIGHT0: the directional light that lights the world, when it is the sun or the moon. LIGHT1 to LIGHT3
//   are not ported, as Magic's sky has one such light.
// - The disc is the light's disc in its luminance: its illuminance over the solid angle of the disc. light0_size is the
//   half angle of the disc, so the disc's solid angle matches the light. Godot compares the angle with the full angular
//   diameter, and draws the disc in the light's energy, as the halo is.
// - The halo blends towards the light's color with a luminance of 1, in the units of the sky's colors. In Godot's
//   units, a light of energy 1 has the same scale as the sky's colors, so the halo is as bright as the sky's
//   brightest colors.
// - The sky cube has no disc (draws_disc false): the directional light already gives the light of the disc, so a disc
//   in the sky's light would count the sun twice. In the disc, the cube has the halo's color.
// - The sky cover texture and the debanding are not ported.
module "ProceduralSky/ProceduralSky";
import Magic.Core.Heap;
import Magic.Core.Pass;
import DeferredRendering.CubeFaces;

// The twin of SkyConstants in SkyConstants.cs: Godot's uniforms of the material, the light, and the cube.
public struct SkyConstants
{
    // Godot's sky_top_color: the color times skyEnergyMultiplier, linear.
    public float3 sky_top_color;
    public float inv_sky_curve;
    public float3 sky_horizon_color;
    public float inv_ground_curve;
    // Godot's ground_bottom_color: the color times groundEnergyMultiplier, linear.
    public float3 ground_bottom_color;
    // The cosine of the angle from the light at which its halo starts.
    public float sun_angle_max;
    public float3 ground_horizon_color;
    public float inv_sun_curve;
    // LIGHT0_DIRECTION: the unit direction towards the light.
    public float3 light0_direction;
    // LIGHT0_SIZE: the half angle of the light's disc, in radians.
    public float light0_size;
    // LIGHT0_COLOR * LIGHT0_ENERGY: the light's color with a luminance of 1.
    public float3 light0_color;
    // LIGHT0_ENABLED: 1 when the light is the sun or the moon.
    public uint light0_enabled;
    // The luminance of the light's disc, in nits.
    public float3 light0_luminance;
    // Godot's exposure: the material's energyMultiplier.
    public float exposure;
    // Nits for a color of 1.
    public float luminance_multiplier;
    // The environment that the filter reads (DeferredRendering/EnvironmentFilter.slang). RenderSkyCube writes its
    // level 0.
    public uint cube;
    // Texels along an edge of a face of the sky cube.
    public uint face_size;
}

// The most that a half float holds. The light of the sun's disc times the exposure, or of a sky with a large
// energyMultiplier, can be more, which a half float would hold as infinity.
public static const float HALF_MAX = 65504.0;

// Godot's sky(): the light that comes from direction EYEDIR, in nits. With draws_disc, it has the light's disc.
public float3 procedural_sky(SkyConstants params, float3 EYEDIR, bool draws_disc)
{
    float v_angle = clamp(EYEDIR.y, -1.0, 1.0);
    float3 sky = lerp(
        params.sky_top_color, params.sky_horizon_color, clamp(pow(1.0 - v_angle, params.inv_sky_curve), 0.0, 1.0));

    bool is_disc = false;
    if (params.light0_enabled != 0u)
    {
        float sun_angle = dot(params.light0_direction, EYEDIR);
        float sun_size = cos(params.light0_size);
        if (draws_disc && sun_angle > sun_size)
        {
            is_disc = true;
        }
        else if (sun_angle > params.sun_angle_max)
        {
            float c2 = (sun_size - sun_angle) / (sun_size - params.sun_angle_max);
            sky = lerp(sky, params.light0_color, clamp(pow(1.0 - c2, params.inv_sun_curve), 0.0, 1.0));
        }
    }

    float3 ground = lerp(
        params.ground_bottom_color, params.ground_horizon_color,
        clamp(pow(1.0 + v_angle, params.inv_ground_curve), 0.0, 1.0));

    // The ground hides the disc below the horizon, as it hides the sky.
    float above = step(0.0, EYEDIR.y);
    if (is_disc && above > 0.0)
        return params.light0_luminance;

    return lerp(ground, sky, above) * params.exposure * params.luminance_multiplier;
}

// Draws the sky with no disc into each texel of the sky cube: six faces side by side, in the order and with the UVs of
// dir_to_cube_uv (DeferredRendering/EnvironmentLight.slang), as the filter reads them. So the direction of a texel is
// that of sample_cube_dir.
[shader("compute")]
[numthreads(8, 8, 1)]
void RenderSkyCube(uint3 id : SV_DispatchThreadID)
{
    SkyConstants params = LoadConstants<SkyConstants>();
    if (id.x >= params.face_size * 6u || id.y >= params.face_size)
        return;

    uint face = id.x / params.face_size;
    float2 face_uv = (float2(id.x % params.face_size, id.y) + 0.5) / float(params.face_size);
    float3 light = procedural_sky(params, sample_cube_dir(face_uv, face), false);
    StorageRef cube = { params.cube, 0u };
    cube.Store(id.xy, float4(min(light, HALF_MAX), 1.0));
}
