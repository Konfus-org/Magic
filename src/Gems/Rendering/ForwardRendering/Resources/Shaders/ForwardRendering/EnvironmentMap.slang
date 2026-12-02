// The light of the sky at a surface, through the constants of the gem that filters the sky. Without that gem, there
// is none.
//
// The SkyLight gem fills this module. It is a port of compute_radiances (the path without MULTIPLE_LIGHT_PROBES_IN_ARRAY),
// compute_multiscatter, environment_map_light and radiance_sample_direction of
// crates/bevy_pbr/src/light_probe/environment_map.wesl, of sample_cube_dir, CubeUV and dir_to_cube_uv of
// crates/bevy_pbr/src/render/utils.wesl, and of cubemap_uv of crates/bevy_pbr/src/render/pbr_lighting.wesl, Bevy
// v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md of the SkyLight gem).
//
// Changes from the source:
// - environment_map_light and compute_radiances take the direction along which the diffuse map is read, which the
//   forward shading bends with the ambient occlusion's bent normal (ForwardRendering/AmbientOcclusion.slang). Bevy
//   reads it along N, which callers without a bent normal pass.
// - Magic has no cube textures. A filtered map is six bordered faces side by side in a 2D texture, in the order and
//   with the UVs of dir_to_cube_uv. Each face has a border of one texel all round, which the filter fills with the
//   light of the directions just past the face's edge. So a bilinear sample at a face's edge blends with the light
//   past the edge, and the faces meet with no seam, as a cube texture's seamless filtering does. The specular map has
//   one such texture for each mip level, and specular_map_sample blends the two levels round the wanted level, as a
//   cube texture's linear mip filter does.
// - Magic's world is left-handed, with +Y up and +Z forward: the axes of a cube texture. So a world direction samples
//   the maps as it is. Bevy's world is right-handed with -Z forward, and Bevy negates the z of the direction for its
//   cube textures; Magic does not. Magic's sky has no rotation, so Bevy's view_rotation is left out.
// - There is one environment map, the sky's, so only the path without MULTIPLE_LIGHT_PROBES_IN_ARRAY is ported, with
//   no parallax correction. With no constants (id 0), there is no light, as Bevy's view_cubemap_index < 0.
// - Magic's materials have no clearcoat and no lightmaps, so environment_map_light_clearcoat and the LIGHTMAP branch
//   are not ported.
// - The constants are the SkyLight gem's, read from the heap, where Bevy reads its view bindings. environment_map_light
//   does not unpack the roughness and n·v, which it does not use.
// - cubemap_direction is the inverse of cubemap_uv for CUBEMAP_TYPE_SEQUENCE_HORIZONTAL. It is not in Bevy. It gives
//   the direction of a texel of the SkyCube record, which is laid out as cubemap_uv reads it.
module "ForwardRendering/EnvironmentMap";
import Core.Heap;
import ForwardRendering.PbrLighting;

// The most mip levels of the specular map: a face of 4096 texels.
public static const uint ENVIRONMENT_MAP_MAX_LEVELS = 13u;

// The heap id of the constants of the filtered sky; 0 when no gem makes it.
public struct EnvironmentMapRef
{
    public uint id;
}

// The twin of EnvironmentMapConstants in the SkyLight gem's Renderer.cs: Bevy's light_probes fields of the view's
// environment map, and its maps.
public struct EnvironmentMapConstants
{
    // The diffuse irradiance: six bordered faces of diffuse_face_size texels.
    public TextureRef diffuse_environment_map;
    // A linear sampler that clamps.
    public SamplerRef environment_map_sampler;
    public uint diffuse_face_size;
    // Texels along an edge of a face of mip level 0 of the specular map, without the border.
    public uint specular_face_size;
    // The level of the specular map for a perceptual roughness of 1: its count of levels less 1.
    public uint smallest_specular_mip_level_for_view;
    // What the maps are multiplied by, as Bevy's EnvironmentMapLight::intensity.
    public float intensity_for_view;
    // Each mip level of the specular radiance, six bordered faces of specular_face_size >> level texels.
    public TextureRef specular_environment_maps[ENVIRONMENT_MAP_MAX_LEVELS];
}

public struct EnvironmentMapLight
{
    public float3 diffuse;
    public float3 specular;
}

public struct EnvironmentMapRadiances
{
    public float3 irradiance;
    public float3 radiance;
}

public struct MultiscatterResult
{
    public float3 FssEss;
    public float3 FmsEms;
    public float3 Edss;
}

// The cube faces of dir_to_cube_uv and sample_cube_dir: +X, -X, +Y, -Y, +Z, -Z.
public struct CubeUV
{
    public float2 uv;
    public uint face;
}

// Convert UV and face index to direction vector. A UV past 0 to 1 gives a direction past the face's edge.
public float3 sample_cube_dir(float2 uv, uint face)
{
    // Convert from [0,1] to [-1,1]
    float2 uvc = 2.0 * uv - 1.0;

    // Generate direction based on the cube face
    float3 dir;
    switch (face)
    {
    case 0u: dir = float3(1.0, -uvc.y, -uvc.x); break;  // +X
    case 1u: dir = float3(-1.0, -uvc.y, uvc.x); break;  // -X
    case 2u: dir = float3(uvc.x, 1.0, uvc.y); break;    // +Y
    case 3u: dir = float3(uvc.x, -1.0, -uvc.y); break;  // -Y
    case 4u: dir = float3(uvc.x, -uvc.y, 1.0); break;   // +Z
    case 5u: dir = float3(-uvc.x, -uvc.y, -1.0); break; // -Z
    default: dir = float3(0.0); break;
    }
    return normalize(dir);
}

// Convert direction vector to cube face UV
public CubeUV dir_to_cube_uv(float3 dir)
{
    float3 abs_dir = abs(dir);
    uint face = 0u;
    float2 uv = float2(0.0);

    // Find the dominant axis to determine face
    if (abs_dir.x >= abs_dir.y && abs_dir.x >= abs_dir.z)
    {
        // X axis is dominant
        if (dir.x > 0.0)
        {
            face = 0u; // +X
            uv = float2(-dir.z, -dir.y) / dir.x;
        }
        else
        {
            face = 1u; // -X
            uv = float2(dir.z, -dir.y) / abs_dir.x;
        }
    }
    else if (abs_dir.y >= abs_dir.x && abs_dir.y >= abs_dir.z)
    {
        // Y axis is dominant
        if (dir.y > 0.0)
        {
            face = 2u; // +Y
            uv = float2(dir.x, dir.z) / dir.y;
        }
        else
        {
            face = 3u; // -Y
            uv = float2(dir.x, -dir.z) / abs_dir.y;
        }
    }
    else
    {
        // Z axis is dominant
        if (dir.z > 0.0)
        {
            face = 4u; // +Z
            uv = float2(dir.x, -dir.y) / dir.z;
        }
        else
        {
            face = 5u; // -Z
            uv = float2(-dir.x, -dir.y) / abs_dir.z;
        }
    }

    // Convert from [-1,1] to [0,1]
    CubeUV cube_uv;
    cube_uv.uv = uv * 0.5 + 0.5;
    cube_uv.face = face;
    return cube_uv;
}

// Where a map of six bordered faces of face_size texels is sampled for dir: in the face of dir_to_cube_uv, one texel in
// from the face's block, so the sample at an edge blends with the border.
public float2 get_bordered_cube_uv(float3 dir, uint face_size)
{
    CubeUV cube_uv = dir_to_cube_uv(dir);
    float block = float(face_size + 2u);
    float2 texel = 1.0 + cube_uv.uv * float(face_size);
    return float2((float(cube_uv.face) * block + texel.x) / (6.0 * block), texel.y / block);
}

// The direction of the centre of texel `texel` of the block of face `face` of a bordered map: the inverse of
// get_bordered_cube_uv. The border texels, at 0 and face_size + 1, look just past the face's edges.
public float3 get_bordered_cube_dir(uint2 texel, uint face, uint face_size)
{
    return sample_cube_dir((float2(texel) - 0.5) / float(face_size), face);
}

// The faces of CUBEMAP_TYPE_SEQUENCE_HORIZONTAL, by their place in the texture.
public static const uint CUBEMAP_TYPE_SEQUENCE_HORIZONTAL = 3u;

public static const uint X_PLUS = 0u;
public static const uint X_MINUS = 1u;
public static const uint Y_PLUS = 2u;
public static const uint Y_MINUS = 3u;
public static const uint Z_MINUS = 4u;
public static const uint Z_PLUS = 5u;

// The UV of the SkyCube texture at which `direction` is read: Bevy's cubemap_uv for CUBEMAP_TYPE_SEQUENCE_HORIZONTAL, its
// only layout here.
public float2 cubemap_uv(float3 direction)
{
    float3 abs_direction = abs(direction);
    float max_axis = max(abs_direction.x, max(abs_direction.y, abs_direction.z));

    uint face_index = max_axis != abs_direction.x
        ? (max_axis != abs_direction.y ? (direction.z < 0.0 ? Z_MINUS : Z_PLUS) : (direction.y < 0.0 ? Y_MINUS : Y_PLUS))
        : (direction.x < 0.0 ? X_MINUS : X_PLUS);

    float2 face_uv;
    float divisor;
    switch (face_index)
    {
    case X_PLUS: face_uv = float2(direction.z, -direction.y); divisor = direction.x; break;
    case X_MINUS: face_uv = float2(-direction.z, -direction.y); divisor = -direction.x; break;
    case Y_PLUS: face_uv = float2(direction.x, -direction.z); divisor = direction.y; break;
    case Y_MINUS: face_uv = float2(direction.x, direction.z); divisor = -direction.y; break;
    case Z_PLUS: face_uv = float2(direction.x, direction.y); divisor = direction.z; break;
    default: face_uv = float2(direction.x, -direction.y); divisor = -direction.z; break; // Z_MINUS
    }
    face_uv = (face_uv / divisor) * 0.5 + 0.5;

    float2 face_size = float2(1.0 / 6.0, 1.0);
    float2 corner_uv = float2(float(face_index), 0.0);
    return (corner_uv + face_uv) * face_size;
}

// The direction that the SkyCube texture holds at `face_uv` of face `face_index`: the inverse of cubemap_uv.
public float3 cubemap_direction(uint face_index, float2 face_uv)
{
    float2 c = face_uv * 2.0 - 1.0;
    float3 direction;
    switch (face_index)
    {
    case X_PLUS: direction = float3(1.0, -c.y, c.x); break;
    case X_MINUS: direction = float3(-1.0, -c.y, -c.x); break;
    case Y_PLUS: direction = float3(c.x, 1.0, -c.y); break;
    case Y_MINUS: direction = float3(c.x, -1.0, c.y); break;
    case Z_PLUS: direction = float3(c.x, c.y, 1.0); break;
    default: direction = float3(c.x, -c.y, -1.0); break; // Z_MINUS
    }
    return normalize(direction);
}

// A level of the specular map, picked with a constant index (get_cascade_map in ForwardRendering/Shadows.slang).
TextureRef get_specular_environment_map(EnvironmentMapConstants constants, uint level)
{
    TextureRef map = constants.specular_environment_maps[0];
    [unroll]
    for (uint i = 1u; i < ENVIRONMENT_MAP_MAX_LEVELS; i++)
    {
        if (level == i)
            map = constants.specular_environment_maps[i];
    }
    return map;
}

// The specular map at `level`, between its two nearest mip levels.
float3 sample_specular_environment_map(EnvironmentMapConstants constants, float3 direction, float level)
{
    uint smallest = constants.smallest_specular_mip_level_for_view;
    float clamped = clamp(level, 0.0, float(smallest));
    uint level0 = uint(clamped);
    uint level1 = min(level0 + 1u, smallest);
    float3 radiance0 = get_specular_environment_map(constants, level0)
        .SampleLevel(constants.environment_map_sampler, get_bordered_cube_uv(direction, constants.specular_face_size >> level0), 0.0)
        .rgb;
    float3 radiance1 = get_specular_environment_map(constants, level1)
        .SampleLevel(constants.environment_map_sampler, get_bordered_cube_uv(direction, constants.specular_face_size >> level1), 0.0)
        .rgb;
    return lerp(radiance0, radiance1, clamped - float(level0));
}

EnvironmentMapRadiances compute_radiances(EnvironmentMapConstants constants, LayerLightingInput input, float3 irradiance_N, bool found_diffuse_indirect)
{
    // Unpack.
    float3 N = input.N;
    float3 R = input.R;
    float perceptual_roughness = input.perceptual_roughness;
    float roughness = input.roughness;

    EnvironmentMapRadiances radiances;
    radiances.irradiance = float3(0.0);

    // Split-sum approximation for image based lighting: https://cdn2.unrealengine.com/Resources/files/2013SiggraphPresentationsNotes-26915738.pdf
    float radiance_level = perceptual_roughness * float(constants.smallest_specular_mip_level_for_view);

    float intensity = constants.intensity_for_view;

    bool enable_diffuse = !found_diffuse_indirect;

    if (enable_diffuse)
    {
        // A world direction is a direction of the cube as it is (see the top of the file).
        float3 irradiance_sample_dir = irradiance_N;
        radiances.irradiance = constants.diffuse_environment_map
            .SampleLevel(constants.environment_map_sampler, get_bordered_cube_uv(irradiance_sample_dir, constants.diffuse_face_size), 0.0)
            .rgb * intensity;
    }

    float3 radiance_sample_dir = radiance_sample_direction(N, R, roughness);
    radiances.radiance = sample_specular_environment_map(constants, radiance_sample_dir, radiance_level) * intensity;

    return radiances;
}

// Multiscattering approximation: https://www.jcgt.org/published/0008/01/03/paper.pdf
//
// We initially used this (https://bruop.github.io/ibl) reference with Roughness Dependent
// Fresnel, but it made fresnel very bright so we reverted to the "typical" fresnel term.
MultiscatterResult compute_multiscatter(float3 F0, float2 F_ab, float Ems, float specular_occlusion)
{
    float3 FssEss = (F0 * F_ab.x + F_ab.y) * specular_occlusion;
    float3 Favg = F0 + (1.0 - F0) / 21.0;
    float3 FmsEms = FssEss * Favg / (1.0 - Ems * Favg) * Ems;
    float3 Edss = 1.0 - (FssEss + FmsEms);

    MultiscatterResult result;
    result.FssEss = FssEss;
    result.FmsEms = FmsEms;
    result.Edss = Edss;
    return result;
}

public EnvironmentMapLight environment_map_light(EnvironmentMapRef environment, LightingInput input, float3 irradiance_N, bool found_diffuse_indirect)
{
    EnvironmentMapLight out;
    out.diffuse = float3(0.0);
    out.specular = float3(0.0);

    // If we have no light probe, bail.
    if (environment.id == 0u)
        return out;

    BufferRef buffer = { environment.id };
    EnvironmentMapConstants constants = buffer.Load<EnvironmentMapConstants>(0u);

    // Unpack.
    float3 diffuse_color = input.diffuse_color;
    float metallic = input.metallic;
    float2 F_ab = input.F_ab;
    float3 F0_dielectric = input.F0_dielectric;
    float3 F0_metallic = input.F0_metallic;

    EnvironmentMapRadiances radiances = compute_radiances(constants, input.layers[LAYER_BASE], irradiance_N, found_diffuse_indirect);

    if (all(radiances.irradiance == float3(0.0)) && all(radiances.radiance == float3(0.0)))
        return out;

    // No real world material has specular values under 0.02, so we use this range as a
    // "pre-baked specular occlusion" that extinguishes the fresnel term, for artistic control.
    // See: https://google.github.io/filament/Filament.md.html#specularocclusion
    float3 F0_surface = lerp(F0_dielectric, F0_metallic, metallic);
    float specular_occlusion = saturate(dot(F0_surface, float3(50.0 * 0.33)));

    // Compute per-material (dielectric and metallic separately) then mix the results.
    // We can't use F0 directly as the multiscattering term is nonlinear.
    float Ems = 1.0 - (F_ab.x + F_ab.y);

    MultiscatterResult ms_dielectric = compute_multiscatter(F0_dielectric, F_ab, Ems, specular_occlusion);
    MultiscatterResult ms_metallic = compute_multiscatter(F0_metallic, F_ab, Ems, specular_occlusion);

    float3 FssEss = lerp(ms_dielectric.FssEss, ms_metallic.FssEss, metallic);
    float3 FmsEms = lerp(ms_dielectric.FmsEms, ms_metallic.FmsEms, metallic);
    float3 kD = diffuse_color * ms_dielectric.Edss;

    if (!found_diffuse_indirect)
        out.diffuse = (FmsEms + kD) * radiances.irradiance;

    out.specular = FssEss * radiances.radiance;

    return out;
}

// "Moving Frostbite to Physically Based Rendering 3.0", listing 22
// https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf#page=70
float3 radiance_sample_direction(float3 N, float3 R, float roughness)
{
    float smoothness = saturate(1.0 - roughness);
    float lerp_factor = smoothness * (sqrt(smoothness) + roughness);
    return lerp(N, R, lerp_factor);
}
