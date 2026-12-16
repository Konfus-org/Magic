// The shadows of the maps, which the pass of the surfaces' shadows fetches (ShadowMaps/SurfaceShadows.slang): a port
// of Bevy's crates/bevy_pbr/src/render/shadows.wesl and shadow_sampling.wesl, and the spiral of
// crates/bevy_pbr/src/render/utils.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
// Bevy's orthonormalize (crates/bevy_render/src/maths.wesl) is GetOrthonormalBasis of Core/Math.slang, and its
// interleaved_gradient_noise and the taps of its spiral (SpiralOffsets) are in Core/Noise.slang.
//
// The sun's soft shadow is a port of sample_directional_soft_shadow and its call in the directional light loop, of
// servers/rendering/renderer_rd/shaders/scene_forward_lights_inc.glsl and forward_clustered/scene_forward_clustered.glsl,
// with get_vogel_disk of servers/rendering/renderer_rd/renderer_scene_render_rd.cpp, Godot 4.5-stable, MIT
// (THIRD-PARTY-NOTICES.md). Changes from that source:
// - The disc turns with Bevy's random_rotation_matrix, which is Godot's quick_hash with the same step for each frame.
// - The comparison of textureProj on a sampler2DShadow is sample_shadow_map_hardware.
// - The width of the penumbra is Fernando 2005, "Percentage-Closer Soft Shadows", equation 1, for a light at
//   infinity: (receiver - blocker) times the tangent of half the sun's angle. Godot divides by the blocker's distance
//   from the near plane, which is 0 for a caster that clamps to that plane, and takes the tangent of the whole angle.
// - Bevy's least blur stays the least, so the edge where a shadow meets its caster is as Bevy's PCSS draws it.
// - A tap is a blocker when its depth is above blocker_depth, which is the receiver's depth for a cascade's map, as
//   Godot's. For a far caster map it is the depth of the plane that splits the casters of the two maps.
//
// The far caster maps are Magic's own, with no source (sample_directional_cascade). Godot's filter takes one mean
// distance of the blockers around a receiver. Where a tree far towards the sun and a window frame near the receiver
// were both blockers, the frame's edge took the wide penumbra of the tree, and the sun patch on a floor had no straight
// edge. A map keeps only the first surface from the light, so one map cannot give both blockers. So each of the first
// cascades has two maps: its own with the casters within the caster reach, and a far caster map with the casters
// farther towards the sun. Each map takes Godot's filter with the mean distance of its own blockers, and the product
// of the two is the part of the sun that a receiver sees, as for two blockers that do not depend on each other.
//
// Changes from the source:
// - Magic has no cube textures, no texture arrays and no comparison samplers. So each shadow view has a 2D depth
//   texture of its own, and the constants hold the heap id of each: the cascades of the sun, and for each clustered
//   light its six cube faces or its spot map. A light that has no map (beyond the gem's count) is unshadowed.
// - The hardware 2x2 comparison of textureSampleCompare is a manual 2x2 gather (GatherRed) with Bevy's
//   GreaterEqual test and the bilinear weights: sample_shadow_map_hardware.
// - A point light's lookup picks its cube face and the texel on it with the face selection of cubemap_uv
//   (crates/bevy_pbr/src/render/pbr_lighting.wesl) and the layout of the faces as Bevy draws them (CUBE_MAP_FACES).
//   This is the hardware cube layout, which differs from cubemap_uv's sky layout on the -Z face. The 2x2 gather
//   clamps at the edge of a face, where the hardware cube filter reads across into the next face.
// - Magic is left-handed with +Z forward. Bevy flips z before it samples a cube (flip_z), as cubes are left-handed;
//   Magic's light-space vector is already left-handed, so it is used as it is. A view z and a light's view z are
//   positive in front, where Bevy's are negative, so get_cascade_index, fetch_directional_shadow and fetch_spot_shadow
//   use z where Bevy uses -z, and the spot light's view looks along its direction, not against it.
// - Bevy scales each light's shadow_normal_bias as it extracts the light: by the texel size at 1 m and by sqrt(2) for
//   the worst-case diagonal. Magic's light rows hold the bias unscaled, so the fetch functions apply that scale, with
//   the texel size from the size of the light's own map.
// - Only Bevy's default filter, ShadowFilteringMethod::Gaussian, is ported: Castano '13 for directional and spot
//   lights, and the Gaussian over the 8 D3D sample points for point lights. PCSS takes the path of
//   SHADOW_FILTER_METHOD_TEMPORAL: the noise of random_rotation_matrix turns with the frame count, and the temporal
//   anti-aliasing takes the mean of the frames. The hardware 2x2 filter is not ported, so its parameters are gone.
// - The lights, the cascades and the maps are passed in, as Magic reads them from the heap, and the loops over the
//   8 samples are loops, not 8 written-out lines.
// - A depth of 0, the far plane, is outside a cascade. The PCSS divides by the depth, and a receiver on the far plane
//   with no blocker gave 0/0, a NaN.
// - Each sample of a point light's PCSS compares with the depth of the receiver's plane along its own direction
//   (get_receiver_plane_depth), not with the receiver's one depth: the receiver plane depth bias of Isidoro 2006, as
//   MJP's Shadows sample does it for cascades.
// - A rect light casts a shadow, which Bevy's does not: fetch_point_shadow takes it as a point light at the centre of
//   its rectangle. Its soft_shadow_size is the radius of a disc with the area of the rectangle, and its cube face
//   projection comes from get_cube_face_projection of DeferredRendering/Lights.slang, as its row holds its rotation in
//   light_custom_data.
module "ShadowMaps/Shadows";
import Core.Noise;
import Core.Math;
import Core.Heap;
import DeferredRendering.Lights;
import GpuCulling.CullView;

// The most cascades of the directional light: Bevy's MAX_CASCADES_PER_LIGHT.
public static const uint MAX_CASCADES_PER_LIGHT = 4u;

// The first cascades of the directional light that have a far caster map: the twin of FarCasterMapCount in the gem's
// Renderer.cs.
static const uint FAR_CASTER_MAP_COUNT = 2u;

// The proportion of overlap of each cascade with the cascade before it: Bevy's CascadeShadowConfig default, the twin
// of OverlapProportion in the gem's Renderer.cs.
static const float CASCADES_OVERLAP_PROPORTION = 0.2;

// The heap id of the constants of the shadow maps; 0 when the gem drew no map.
public struct ShadowsRef
{
    public uint id;
}

// The twin of GpuShadowLight in GpuShadowLight.cs: the maps of one clustered light. The six cube faces of a point or
// rect light are in Bevy's order (+X, -X, +Y, -Y, +Z, -Z); a spot light's map is the first. Each id is 0 for a light
// with no map.
public struct GpuShadowLight
{
    public TextureRef faces[6];
}

// The twin of ShadowConstants in Constants.cs: what the pass of the surfaces' shadows reads of the shadow maps.
public struct ShadowConstants
{
    // The depth of each cascade of the directional light.
    public TextureRef cascades[MAX_CASCADES_PER_LIGHT];
    // The far caster map of each of the first cascades: the depth of the casters that are farther towards the light
    // than the cascade's near plane. Its row in fitted is after the rows of the cascades, with the depth of that
    // plane in extra.
    public TextureRef far_caster_maps[FAR_CASTER_MAP_COUNT];
    // Linear and clamped: the gathers of the comparisons and the depth of the blocker search.
    public SamplerRef sampler;
    // A row for each clustered light, by its index.
    public ArrayRef<GpuShadowLight> lights;
    // The cascades of the sun that the gem fitted on the GPU in this frame, which replace the light's own, each with
    // its far bound in extra; none when fitted_count is 0.
    public ArrayRef<GpuCullView> fitted;
    public uint fitted_count;
    // How many of the first cascades have a far caster map: none in a capture view.
    public uint far_caster_count;
}

static const float SQRT_2 = 1.4142135623730951;

// Numbers determined by trial and error that gave nice results.
static const float SPOT_SHADOW_TEXEL_SIZE = 0.0134277345;
static const float POINT_SHADOW_SCALE = 0.003;
static const float POINT_SHADOW_TEMPORAL_OFFSET_SCALE = 0.5;

// These are the standard MSAA sample point positions from D3D. They were chosen
// to get a reasonable distribution that's not too regular.
//
// https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_standard_multisample_quality_levels?redirectedfrom=MSDN
static const float2 D3D_SAMPLE_POINT_POSITIONS[8] = {
    float2(0.125, -0.375),
    float2(-0.125, 0.375),
    float2(0.625, 0.125),
    float2(-0.375, -0.625),
    float2(-0.625, 0.625),
    float2(-0.875, -0.125),
    float2(0.375, 0.875),
    float2(0.875, -0.875),
};

// And these are the coefficients corresponding to the probability distribution
// function of a 2D Gaussian lobe with zero mean and the identity covariance
// matrix at those points.
static const float D3D_SAMPLE_POINT_COEFFS[8] = {
    0.157112,
    0.157112,
    0.138651,
    0.130251,
    0.114946,
    0.114946,
    0.107982,
    0.079001,
};

// Godot's get_vogel_disk for the 32 samples of its SHADOW_QUALITY_SOFT_ULTRA: for sample i, a radius of
// sqrt(i + 0.5) / sqrt(32) at an angle of i * 2.4, its golden angle. Godot's directional shadow uses this one kernel
// and its count for the blocker search and for the filter, so both loops take 32 samples.
// Magic: SOFT_LOW's 8 samples were too few. Where the sun comes through trees, the penumbra is wide and only a few
// percent of the sun is visible, less than one sample's 1/8. Each pixel then flickered between 0 and 1/8, and the
// neighbourhood clamp of the temporal anti-aliasing removed the rare lit samples, so the patch was grainy and too dark.
// The cost in the cabin room is about 0.45 ms more in Debug.
static const float2 DIRECTIONAL_PENUMBRA_SHADOW_KERNEL[32] = {
    float2(0.125000, 0.000000),
    float2(-0.159650, 0.146242),
    float2(0.024457, -0.278436),
    float2(0.201193, 0.262481),
    float2(-0.369258, -0.065373),
    float2(0.349843, -0.222451),
    float2(-0.117098, 0.435216),
    float2(-0.223025, -0.429692),
    float2(0.484063, 0.176940),
    float2(-0.503710, 0.207729),
    float2(0.242979, -0.518735),
    float2(0.179183, 0.572074),
    float2(-0.540619, -0.313618),
    float2(0.634436, -0.139161),
    float2(-0.387429, 0.550476),
    float2(-0.089059, -0.690249),
    float2(0.548799, 0.463081),
    float2(-0.738897, 0.030093),
    float2(0.539310, -0.535976),
    float2(-0.036603, 0.779766),
    float2(-0.512365, -0.614904),
    float2(0.812275, 0.109929),
    float2(-0.688698, 0.478352),
    float2(0.188793, -0.835902),
    float2(0.434363, 0.759575),
    float2(-0.850199, -0.272098),
    float2(0.826467, -0.380890),
    float2(-0.358737, 0.854800),
    float2(-0.318493, -0.888362),
    float2(0.849432, 0.447594),
    float2(-0.944309, 0.247803),
    float2(0.537547, -0.833918)
};

static const uint X_PLUS = 0u;
static const uint X_MINUS = 1u;
static const uint Y_PLUS = 2u;
static const uint Y_MINUS = 3u;
static const uint Z_PLUS = 4u;
static const uint Z_MINUS = 5u;

// A cube face, and the place on it, of a direction.
struct CubeFaceUv
{
    uint face;
    float2 uv;
}

ShadowConstants load_shadow_constants(ShadowsRef shadows)
{
    BufferRef buffer = { shadows.id };
    return buffer.Load<ShadowConstants>(0u);
}

// The functions below pick one item of an array that the shader holds by value, with a loop that is unrolled, so each
// index into the array is a constant. An index that is known only as the shader runs makes the compiler keep the whole
// array in memory for each pixel, which makes the shading slow.

// The depth map of a cascade of the sun.
TextureRef get_cascade_map(ShadowConstants constants, uint index)
{
    TextureRef map = constants.cascades[0];
    [unroll]
    for (uint i = 1u; i < MAX_CASCADES_PER_LIGHT; i++)
    {
        if (index == i)
            map = constants.cascades[i];
    }
    return map;
}

// The far caster map of one of the first cascades of the sun.
TextureRef get_far_caster_map(ShadowConstants constants, uint index)
{
    TextureRef map = constants.far_caster_maps[0];
    [unroll]
    for (uint i = 1u; i < FAR_CASTER_MAP_COUNT; i++)
    {
        if (index == i)
            map = constants.far_caster_maps[i];
    }
    return map;
}

// The depth map of a face of a point light's cube.
TextureRef get_face_map(GpuShadowLight maps, uint face)
{
    TextureRef map = maps.faces[0];
    [unroll]
    for (uint i = 1u; i < 6u; i++)
    {
        if (face == i)
            map = maps.faces[i];
    }
    return map;
}

// The cube face that a direction from the light points at, and the place on it: the face selection of cubemap_uv, and
// the face's own view as Bevy draws it.
CubeFaceUv cube_face_uv(float3 direction)
{
    float3 abs_direction = abs(direction);
    float max_axis = max(abs_direction.x, max(abs_direction.y, abs_direction.z));

    uint face_index;
    if (max_axis == abs_direction.x)
        face_index = direction.x < 0.0 ? X_MINUS : X_PLUS;
    else if (max_axis == abs_direction.y)
        face_index = direction.y < 0.0 ? Y_MINUS : Y_PLUS;
    else
        face_index = direction.z < 0.0 ? Z_MINUS : Z_PLUS;

    float2 face_uv;
    float divisor;
    switch (face_index)
    {
    case X_PLUS: face_uv = float2(-direction.z, -direction.y); divisor = direction.x; break;
    case X_MINUS: face_uv = float2(direction.z, -direction.y); divisor = -direction.x; break;
    case Y_PLUS: face_uv = float2(direction.x, direction.z); divisor = direction.y; break;
    case Y_MINUS: face_uv = float2(direction.x, -direction.z); divisor = -direction.y; break;
    case Z_PLUS: face_uv = float2(direction.x, -direction.y); divisor = direction.z; break;
    default: face_uv = float2(-direction.x, -direction.y); divisor = -direction.z; break;
    }

    CubeFaceUv out;
    out.face = face_index;
    out.uv = (face_uv / divisor) * 0.5 + 0.5;
    return out;
}

/// Do the lookup, using 2x2 PCF and comparison
float sample_shadow_map_hardware(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    // The texels that a bilinear sample at light_local weighs, each lit where the depth is as near as it or nearer:
    // Bevy's GreaterEqual comparison, as depth is reversed.
    float2 texel = light_local * float2(shadow_map.GetSize(0u)) - 0.5;
    float2 weight = frac(texel);
    float4 lit = step(shadow_map.GatherRed(shadow_sampler, light_local), float4(depth));
    return lerp(lerp(lit.w, lit.z, weight.x), lerp(lit.x, lit.y, weight.x), weight.y);
}

/// Does a single sample of the blocker search, a part of the PCSS algorithm.
/// This is the variant used for directional lights.
float2 search_for_blockers_in_shadow_map_hardware(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    float sampled_depth = shadow_map.SampleLevel(shadow_sampler, light_local, 0.0).r;
    return sampled_depth >= depth ? float2(sampled_depth, 1.0) : float2(0.0);
}

/// https://web.archive.org/web/20230210095515/http://the-witness.net/news/2013/09/shadow-mapping-summary-part-1
float sample_shadow_map_castano_thirteen(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));
    float2 inv_shadow_map_size = 1.0 / shadow_map_size;

    float2 uv = light_local * shadow_map_size;
    float2 base_uv = floor(uv + 0.5);
    float s = (uv.x + 0.5 - base_uv.x);
    float t = (uv.y + 0.5 - base_uv.y);
    base_uv -= 0.5;
    base_uv *= inv_shadow_map_size;

    float uw0 = (4.0 - 3.0 * s);
    float uw1 = 7.0;
    float uw2 = (1.0 + 3.0 * s);

    float u0 = (3.0 - 2.0 * s) / uw0 - 2.0;
    float u1 = (3.0 + s) / uw1;
    float u2 = s / uw2 + 2.0;

    float vw0 = (4.0 - 3.0 * t);
    float vw1 = 7.0;
    float vw2 = (1.0 + 3.0 * t);

    float v0 = (3.0 - 2.0 * t) / vw0 - 2.0;
    float v1 = (3.0 + t) / vw1;
    float v2 = t / vw2 + 2.0;

    float sum = 0.0;

    sum += uw0 * vw0 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u0, v0) * inv_shadow_map_size), depth);
    sum += uw1 * vw0 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u1, v0) * inv_shadow_map_size), depth);
    sum += uw2 * vw0 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u2, v0) * inv_shadow_map_size), depth);

    sum += uw0 * vw1 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u0, v1) * inv_shadow_map_size), depth);
    sum += uw1 * vw1 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u1, v1) * inv_shadow_map_size), depth);
    sum += uw2 * vw1 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u2, v1) * inv_shadow_map_size), depth);

    sum += uw0 * vw2 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u0, v2) * inv_shadow_map_size), depth);
    sum += uw1 * vw2 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u1, v2) * inv_shadow_map_size), depth);
    sum += uw2 * vw2 * sample_shadow_map_hardware(shadow_map, shadow_sampler, base_uv + (float2(u2, v2) * inv_shadow_map_size), depth);

    return sum * (1.0 / 144.0);
}

float map(float min1, float max1, float min2, float max2, float value)
{
    return min2 + (value - min1) * (max2 - min2) / (max1 - min1);
}

/// Creates a random rotation matrix using interleaved gradient noise.
///
/// See: https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare/
float2x2 random_rotation_matrix(float2 scale, uint frame)
{
    float random_angle = 2.0 * Pi * GetInterleavedGradientNoise(scale, frame);
    float2 m = float2(sin(random_angle), cos(random_angle));
    // Bevy's columns as rows: mul(v, matrix) is Bevy's matrix * v.
    return float2x2(m.y, -m.x, m.x, m.y);
}

/// Calculates the distance between spiral samples for the given texel size and
/// penumbra size. This is used for the Jimenez '14 (i.e. temporal) variant of
/// shadow sampling.
float2 calculate_uv_offset_scale_jimenez_fourteen(TextureRef shadow_map, float texel_size, float blur_size)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));

    // Empirically chosen fudge factor to make PCF look better across different CSM cascades
    float f = map(0.00390625, 0.022949219, 0.015, 0.035, texel_size);
    return f * blur_size / (texel_size * shadow_map_size);
}

float sample_shadow_map_jimenez_fourteen(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float2 frag_coord_xy, uint frame, float texel_size, float blur_size)
{
    float2x2 rotation_matrix = random_rotation_matrix(frag_coord_xy, frame);
    float2 uv_offset_scale = calculate_uv_offset_scale_jimenez_fourteen(shadow_map, texel_size, blur_size);

    // https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare (slides 120-135)
    float sum = 0.0;
    [unroll]
    for (uint i = 0u; i < 8u; i++)
    {
        float2 sample_offset = mul(SpiralOffsets[i], rotation_matrix) * uv_offset_scale;
        sum += sample_shadow_map_hardware(shadow_map, shadow_sampler, light_local + sample_offset, depth);
    }
    return sum / 8.0;
}

/// Performs the blocker search portion of percentage-closer soft shadows (PCSS).
/// This is the variation used for directional lights.
///
/// We can't use Castano '13 here because that has a hard-wired fixed size, while
/// the PCSS algorithm requires a search size that varies based on the size of
/// the light. So we instead use the D3D sample point positions, spaced according
/// to the search size, to provide a sample pattern in a similar manner to the
/// cubemap sampling approach we use for PCF.
///
/// `search_size` is the size of the search region in texels.
float search_for_blockers_in_shadow_map(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float texel_size, float search_size)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));
    float2 uv_offset_scale = search_size / (texel_size * shadow_map_size);

    float2 sum = float2(0.0);
    [unroll]
    for (uint i = 0u; i < 8u; i++)
    {
        float2 offset = D3D_SAMPLE_POINT_POSITIONS[i] * uv_offset_scale;
        sum += search_for_blockers_in_shadow_map_hardware(shadow_map, shadow_sampler, light_local + offset, depth);
    }

    if (sum.y == 0.0)
        return 0.0;
    return sum.x / sum.y;
}

// Bevy's SHADOW_FILTER_METHOD_GAUSSIAN, its default.
float sample_shadow_map(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    return sample_shadow_map_castano_thirteen(shadow_map, shadow_sampler, light_local, depth);
}

/// Samples the shadow map for a directional light when percentage-closer soft
/// shadows are being used.
///
/// We first search for a *blocker*, which is the average depth value of any
/// shadow map samples that are adjacent to the sample we're considering. That
/// allows us to determine the penumbra size; a larger gap between the blocker
/// and the depth of this sample results in a wider penumbra. Finally, we sample
/// the shadow map the same way we do in PCF, using that penumbra width.
///
/// A good overview of the technique:
/// <https://medium.com/@varunm100/soft-shadows-for-mobile-ar-9e8da2e6f4ba>
float sample_shadow_map_pcss(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float2 frag_coord_xy, uint frame, float texel_size, float light_size)
{
    // Determine the average Z value of the closest blocker.
    float z_blocker = search_for_blockers_in_shadow_map(shadow_map, shadow_sampler, light_local, depth, texel_size, light_size);
    // Magic: no blocker found, so no shadow, as Godot's sample_directional_soft_shadow below. The search gives 0 only
    // then: a blocker's reversed depth is above 0.
    if (z_blocker == 0.0)
        return 1.0;
    // Don't let the blur size go below 0.5, or shadows will look unacceptably aliased.
    float blur_size = max((z_blocker - depth) * light_size / depth, 0.5);

    // FIXME: We can't use Castano '13 here because that has a hard-wired fixed
    // size. So we instead use Jimenez '14 unconditionally. In the non-temporal
    // variant this is unfortunately rather noisy. This may be improvable in the
    // future by generating a mip chain of the shadow map and using that to
    // provide better blurs.
    return sample_shadow_map_jimenez_fourteen(shadow_map, shadow_sampler, light_local, depth, frag_coord_xy, frame, texel_size, blur_size);
}

/// Godot's sample_directional_soft_shadow: the soft shadow of a directional light.
///
/// `tex_scale` is the radius of the blocker search in the map's UV: the penumbra of a blocker on the map's near
/// plane, the widest that a blocker in the map can throw on this receiver. `min_tex_scale` is the least radius of the
/// filter. A texel of the map is a blocker when its depth is above `blocker_depth`.
float sample_directional_soft_shadow(TextureRef shadow, SamplerRef shadow_sampler, float3 pssm_coord, float blocker_depth, float2 tex_scale, float2 min_tex_scale, float2 frag_coord_xy, uint frame)
{
    //find blocker
    float blocker_count = 0.0;
    float blocker_average = 0.0;

    float2x2 disk_rotation = random_rotation_matrix(frag_coord_xy, frame);

    [unroll]
    for (uint i = 0u; i < 32u; i++)
    {
        float2 suv = pssm_coord.xy + mul(DIRECTIONAL_PENUMBRA_SHADOW_KERNEL[i], disk_rotation) * tex_scale;
        float d = shadow.SampleLevel(shadow_sampler, suv, 0.0).r;
        if (d > blocker_depth)
        {
            blocker_average += d;
            blocker_count += 1.0;
        }
    }

    //no blockers found, so no shadow
    if (blocker_count == 0.0)
        return 1.0;

    //blockers found, do soft shadow
    blocker_average /= blocker_count;
    // Magic: the depth is linear and 1 at the near plane, so this is (receiver - blocker) / (receiver - near plane),
    // the blocker's part of the search radius. A blocker was found, so the receiver is behind the near plane.
    float penumbra = (blocker_average - pssm_coord.z) / (1.0 - pssm_coord.z);
    tex_scale = max(tex_scale * penumbra, min_tex_scale);

    float s = 0.0;
    [unroll]
    for (uint j = 0u; j < 32u; j++)
    {
        float2 suv = pssm_coord.xy + mul(DIRECTIONAL_PENUMBRA_SHADOW_KERNEL[j], disk_rotation) * tex_scale;
        s += sample_shadow_map_hardware(shadow, shadow_sampler, suv, blocker_depth);
    }

    return s / 32.0;
}

// The lookup of a point light's cube: the face that the direction points at, compared with 2x2 PCF.
float sample_shadow_cubemap_hardware(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth)
{
    CubeFaceUv face = cube_face_uv(light_local);
    return sample_shadow_map_hardware(get_face_map(maps, face.face), shadow_sampler, face.uv, depth);
}

/// Performs one sample of the blocker search. This variation of the blocker
/// search function is for point and spot lights.
float2 search_for_blockers_in_shadow_cubemap_hardware(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth)
{
    CubeFaceUv face = cube_face_uv(light_local);
    return search_for_blockers_in_shadow_map_hardware(get_face_map(maps, face.face), shadow_sampler, face.uv, depth);
}

float sample_shadow_cubemap_at_offset(float2 position, float coeff, float3 x_basis, float3 y_basis, GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth)
{
    return sample_shadow_cubemap_hardware(maps, shadow_sampler, light_local + position.x * x_basis + position.y * y_basis, depth) * coeff;
}

/// This more or less does what Castano13 does, but in 3D space. Castano13 is
/// essentially an optimized 2D Gaussian filter that takes advantage of the
/// bilinear filtering hardware to reduce the number of samples needed. This
/// trick doesn't apply to cubemaps, so we manually apply a Gaussian filter over
/// the standard 8xMSAA pattern instead.
float sample_shadow_cubemap_gaussian(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth, float scale, float distance_to_light)
{
    // Create an orthonormal basis so we can apply a 2D sampling pattern to a
    // cubemap.
    float3x3 basis = GetOrthonormalBasis(normalize(light_local)) * scale * distance_to_light;

    float sum = 0.0;
    [unroll]
    for (uint i = 0u; i < 8u; i++)
        sum += sample_shadow_cubemap_at_offset(D3D_SAMPLE_POINT_POSITIONS[i], D3D_SAMPLE_POINT_COEFFS[i], basis[0], basis[1], maps, shadow_sampler, light_local, depth);
    return sum;
}

// Bevy's SHADOW_FILTER_METHOD_GAUSSIAN, its default.
float sample_shadow_cubemap(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float distance_to_light, float depth)
{
    return sample_shadow_cubemap_gaussian(maps, shadow_sampler, light_local, depth, POINT_SHADOW_SCALE, distance_to_light);
}

// The reversed depth of a point of a cube face, from its distance along the face's axis and the lower-right 2x2
// values of the face's projection.
float get_cube_face_depth(float major_axis_magnitude, float4 projection)
{
    // NOTE: These simplifications come from multiplying:
    // projection * vec4(0, 0, -major_axis_magnitude, 1.0)
    // and keeping only the terms that have any impact on the depth.
    // Projection-agnostic approach:
    float2 zw = -major_axis_magnitude * projection.xy + projection.zw;
    return zw.x / zw.y;
}

// Magic: the depth that a sample of a point light's soft shadow compares with, where Bevy compares every sample with
// the receiver's own depth. It is the receiver plane depth bias (Isidoro 2006, "Shadow Mapping: GPU-based Tips and
// Techniques"), as ComputeReceiverPlaneDepthBias of Shadows/Mesh.hlsl in MJP's Shadows sample (MIT,
// THIRD-PARTY-NOTICES.md) gives each PCF sample the depth of the receiver's plane at its
// offset. That source takes the plane from the screen derivatives of a cascade's coordinates. A cube has no one
// projection, so here the plane is the receiver's point and normal, and the sample's ray meets it.
//
// A light near a floor meets it at a low angle. A sample that points lower than the receiver then lands on floor
// that is nearer than the receiver. With one depth for every sample, the blocker search took that floor as a
// blocker and the filter took it as shadow. A ray that does not meet the plane, or meets it farther than the
// receiver's depth, keeps the receiver's depth, so a wall behind the receiver is no blocker.
float get_receiver_plane_depth(float3 direction, float3 receiver, float3 normal, float4 projection, float depth)
{
    // The plane faces away from the light where a normal map alone turns the surface to the light. The ray then meets
    // the plane behind the light, which is no hit.
    float towards_plane = dot(normal, direction);
    float light_above_plane = -dot(normal, receiver);
    if (towards_plane > -1e-5 || light_above_plane <= 0.0)
        return depth;

    float3 on_plane = abs(direction * (-light_above_plane / towards_plane));
    return max(get_cube_face_depth(max(on_plane.x, max(on_plane.y, on_plane.z)), projection), depth);
}

/// Samples the shadow map for a point or spot light when percentage-closer soft
/// shadows are being used.
///
/// A good overview of the technique:
/// <https://medium.com/@varunm100/soft-shadows-for-mobile-ar-9e8da2e6f4ba>
float sample_shadow_cubemap_pcss(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float distance_to_light, float depth, float light_size, float3 surface_normal, float4 projection, float2 frag_coord_xy, uint frame)
{
    // Magic: Bevy's search_for_blockers_in_shadow_cubemap is as wide as the light and has a fixed pattern.
    // A blocker very near the light, such as a lantern's own frame, shadows the receiver from a wider angle than
    // that, so the search loses it, and the fixed pattern draws its outline as hard edges on the receiver. Here the
    // pattern turns with the frame, as the filter's does, so that edge becomes noise that the TAA resolves.
    float2x2 rotation_matrix = random_rotation_matrix(frag_coord_xy, frame);
    // Create an orthonormal basis so we can apply a 2D sampling pattern to a
    // cubemap.
    float3x3 basis = GetOrthonormalBasis(normalize(light_local));
    float3x3 search_basis = basis * light_size * distance_to_light;
    float2 blockers = float2(0.0);
    [unroll]
    for (uint i = 0u; i < 8u; i++)
    {
        float2 search_offset = mul(SpiralOffsets[i], rotation_matrix);
        float3 direction = light_local + search_offset.x * search_basis[0] + search_offset.y * search_basis[1];
        blockers += search_for_blockers_in_shadow_cubemap_hardware(maps, shadow_sampler, direction, get_receiver_plane_depth(direction, light_local, surface_normal, projection, depth));
    }

    float z_blocker = blockers.y == 0.0 ? 0.0 : blockers.x / blockers.y;

    // Magic: no blocker found, so no shadow, as in sample_shadow_map_pcss.
    if (z_blocker == 0.0)
        return 1.0;

    // Magic: the width of the penumbra of Fernando 2005, "Percentage-Closer Soft Shadows", equation 1: the light's
    // width times (receiver - blocker) / blocker, in metres at the receiver. The light's width is twice light_size,
    // which is its radius. The filter's offsets reach half of the scale (POINT_SHADOW_TEMPORAL_OFFSET_SCALE), so
    // the filter is as wide as the penumbra. With the radius as the width, the filter was half as wide, and a thin
    // caster kept a dark core that a light of that size does not give it. The reversed depths are near / distance,
    // so (z_blocker - depth) / depth is (receiver - blocker) / blocker. Bevy multiplies that by POINT_SHADOW_SCALE,
    // a part of the distance to the light made for its PCF of a few texels, so its penumbra stays a few millimetres
    // wide whatever the light's size, and a caster seen edge-on from the light draws a hard sawtooth. Here the
    // filter spreads over the penumbra, as a part of the distance to the light, which the basis multiplies back.
    // Bevy's least blur of 0.5 stays the least.
    float penumbra = (z_blocker - depth) * 2.0 * light_size / depth;
    // Magic: a scale of at most 1, where the filter is about 47 degrees wide. A wider filter takes the shadow of
    // casters that are far from the direction to the receiver.
    float scale = clamp(penumbra / distance_to_light, POINT_SHADOW_SCALE * 0.5, 1.0);

    // This is a port of the Jimenez14 filter above to the 3D space. It jitters the
    // points in the spiral pattern after first creating a 2D orthonormal basis
    // along the principal light direction.
    float3x3 filter_basis = basis * scale * distance_to_light;
    float sum = 0.0;
    [unroll]
    for (uint j = 0u; j < 8u; j++)
    {
        float2 sample_offset = mul(SpiralOffsets[j], rotation_matrix) * POINT_SHADOW_TEMPORAL_OFFSET_SCALE;
        float3 direction = light_local + sample_offset.x * filter_basis[0] + sample_offset.y * filter_basis[1];
        sum += sample_shadow_cubemap_hardware(maps, shadow_sampler, direction, get_receiver_plane_depth(direction, light_local, surface_normal, projection, depth)) * 0.125;
    }
    return sum;
}

public float fetch_point_shadow(ShadowsRef shadows, uint light_id, GpuLight light, float4 frag_position, float3 surface_normal, float2 frag_coord_xy, uint frame)
{
    if (shadows.id == 0u)
        return 1.0;

    ShadowConstants constants = load_shadow_constants(shadows);
    GpuShadowLight maps = constants.lights[light_id];
    if (maps.faces[0].id == 0u)
        return 1.0;

    // because the shadow maps align with the axes and the frustum planes are at 45 degrees
    // we can get the worldspace depth by taking the largest absolute axis
    float3 surface_to_light = light.position_radius.xyz - frag_position.xyz;
    float3 surface_to_light_abs = abs(surface_to_light);
    float distance_to_light = max(surface_to_light_abs.x, max(surface_to_light_abs.y, surface_to_light_abs.z));

    // Bevy's extraction scales the normal bias: by the texel size of a cube face at 1 world unit from the light,
    // 2 * tan(PI / 4) / its width, and by sqrt(2) for the worst-case diagonal offset.
    float shadow_normal_bias = light.shadow_normal_bias * (2.0 / float(maps.faces[0].GetSize(0u).x)) * SQRT_2;

    // The normal bias here is already scaled by the texel size at 1 world unit from the light.
    // The texel size increases proportionally with distance from the light so multiplying by
    // distance to light scales the normal bias to the texel size at the fragment distance.
    float3 normal_offset = shadow_normal_bias * distance_to_light * surface_normal.xyz;
    // Magic: the bias moves the point toward the light, never past half the way to it. A surface nearer to the light
    // than twice the bias, such as a lantern's glass round its flame, would else be moved onto the light, where the
    // largest axis below is 0 and the depth divides by it into an infinity or a NaN.
    float3 depth_offset = min(light.shadow_depth_bias, 0.5 * length(surface_to_light)) * normalize(surface_to_light.xyz);
    float3 offset_position = frag_position.xyz + normal_offset + depth_offset;

    // similar largest-absolute-axis trick as above, but now with the offset fragment position
    float3 frag_ls = offset_position.xyz - light.position_radius.xyz;
    float3 abs_position_ls = abs(frag_ls);
    float major_axis_magnitude = max(abs_position_ls.x, max(abs_position_ls.y, abs_position_ls.z));

    // Magic: light_custom_data for a point light. A rect light's row holds its rotation there.
    float4 projection = light.get_cube_face_projection();
    float depth = get_cube_face_depth(major_axis_magnitude, projection);

    // If soft shadows are enabled, use the PCSS path. Magic's frag_ls is already left-handed, as a cube is.
    if (light.soft_shadow_size > 0.0)
        return sample_shadow_cubemap_pcss(maps, constants.sampler, frag_ls, distance_to_light, depth, light.soft_shadow_size, surface_normal, projection, frag_coord_xy, frame);

    // Do the lookup, using PCF and comparison.
    return sample_shadow_cubemap(maps, constants.sampler, frag_ls, distance_to_light, depth);
}

public float fetch_spot_shadow(ShadowsRef shadows, uint light_id, GpuLight light, float4 frag_position, float3 surface_normal, float near_z, float2 frag_coord_xy, uint frame)
{
    if (shadows.id == 0u)
        return 1.0;

    ShadowConstants constants = load_shadow_constants(shadows);
    TextureRef shadow_map = constants.lights[light_id].faces[0];
    if (shadow_map.id == 0u)
        return 1.0;

    float3 surface_to_light = light.position_radius.xyz - frag_position.xyz;

    // construct the light view matrix
    float3 spot_dir = light.get_spot_direction();

    // Bevy's extraction scales the normal bias: by the texel size of the map at 1 world unit from the light,
    // 2 * tan(outer angle) / its width, and by sqrt(2) for the worst-case diagonal offset.
    float shadow_normal_bias = light.shadow_normal_bias * (2.0 * light.spot_light_tan_angle / float(shadow_map.GetSize(0u).x)) * SQRT_2;

    // Magic's view matrix z axis is the spot's direction, where Bevy's is the reverse of transform.forward().
    float3 fwd = spot_dir;
    float distance_to_light = dot(-fwd, surface_to_light);
    float3 offset_position = -surface_to_light + (light.shadow_depth_bias * normalize(surface_to_light)) + (surface_normal.xyz * shadow_normal_bias) * distance_to_light;

    float3x3 light_inv_rot = GetOrthonormalBasis(fwd);

    // because the matrix is a pure rotation matrix, the inverse is just the transpose, and to calculate
    // the product of the transpose with a vector we can just post-multiply instead of pre-multiplying.
    // this allows us to keep the matrix construction code identical between CPU and GPU.
    // Magic's basis is rows, so the product with the transpose is mul(matrix, vector).
    float3 projected_position = mul(light_inv_rot, offset_position);

    // divide xy by perspective matrix "f" and by projected.z (projected.z is the projection matrix's w)
    // to get ndc coordinates
    float f_div_z = 1.0 / (light.spot_light_tan_angle * projected_position.z);
    float2 shadow_xy_ndc = projected_position.xy * f_div_z;
    // convert to uv coordinates
    float2 shadow_uv = shadow_xy_ndc * float2(0.5, -0.5) + float2(0.5, 0.5);

    float depth = near_z / projected_position.z;

    // If soft shadows are enabled, use the PCSS path.
    if (light.soft_shadow_size > 0.0)
        return sample_shadow_map_pcss(shadow_map, constants.sampler, shadow_uv, depth, frag_coord_xy, frame, SPOT_SHADOW_TEXEL_SIZE, light.soft_shadow_size);

    return sample_shadow_map(shadow_map, constants.sampler, shadow_uv, depth);
}

// Bevy's hsv_to_rgb of crates/bevy_render/src/color_operations.wesl.
float3 hsv_to_rgb(float3 hsv)
{
    float3 n = float3(5.0, 3.0, 1.0);
    float3 k = fmod(n + hsv.x / (Pi / 3.0), 6.0);
    return hsv.z - hsv.z * hsv.y * max(float3(0.0), min(k, min(4.0 - k, float3(1.0))));
}

// The part of the colour that the cascade view gives to the hue of the cascade.
public static const float CASCADE_OVERLAY_ALPHA = 0.95;

// Bevy's cascade_debug_visualization of crates/bevy_pbr/src/render/shadows.wesl: a hue for each cascade over the
// colour, the ShadowMaps.Cascades debug view.
public float3 cascade_debug_visualization(float3 output_color, ShadowsRef shadows, float view_z)
{
    float overlay_alpha = CASCADE_OVERLAY_ALPHA;
    uint cascade_index = shadows.id == 0u ? 0u : get_cascade_index(load_shadow_constants(shadows), view_z);
    float3 cascade_color_hsv = float3(float(cascade_index) / float(MAX_CASCADES_PER_LIGHT + 1u) * Pi * 2.0, 1.0, 0.5);
    float3 cascade_color = hsv_to_rgb(cascade_color_hsv);
    return (1.0 - overlay_alpha) * output_color + overlay_alpha * cascade_color;
}

/// Converts from world space to the uv position in the light's shadow map.
///
/// The depth is stored in the return value's z coordinate. If the return value's
/// w coordinate is 0.0, then we landed outside the shadow map entirely.
float4 world_to_directional_light_local(GpuCullView cascade, float4 offset_position)
{
    float4 offset_position_clip = mul(offset_position, cascade.clip_from_world);
    if (offset_position_clip.w <= 0.0)
        return float4(0.0);
    float3 offset_position_ndc = offset_position_clip.xyz / offset_position_clip.w;
    // No shadow outside the orthographic projection volume
    // The far plane, at a depth of 0, is outside too: the soft shadows divide by the depth.
    if (any(offset_position_ndc.xy < float2(-1.0)) || offset_position_ndc.z <= 0.0 || any(offset_position_ndc > float3(1.0)))
        return float4(0.0);

    // compute texture coordinates for shadow lookup, compensating for the Y-flip difference
    // between the NDC and texture coordinates
    float2 flip_correction = float2(0.5, -0.5);
    float2 light_local = offset_position_ndc.xy * flip_correction + float2(0.5, 0.5);

    float depth = offset_position_ndc.z;

    return float4(light_local, depth, 1.0);
}

// The part of the directional light that the blockers in one map of a view of the light leave at light_local, the
// receiver's place in that map. A texel is a blocker when its depth is above blocker_depth.
float sample_directional_view(TextureRef shadow_map, SamplerRef shadow_sampler, GpuDirectionalLight light, GpuCullView view, float3 light_local, float blocker_depth, float2 frag_coord_xy, uint frame)
{
    // A sun with a size gets a penumbra that grows with the caster's distance, as Godot's directional soft shadow.
    if (light.soft_shadow_size > 0.0)
    {
        // Godot's test_radius: the receiver's distance from the near plane (its range_pos - range_begin) times the
        // tangent of the light's angle. The depth is 1 - distance / range, and the z column of the view's
        // projection has a length of 1 / range. Godot's uv_scale is 1 / the width of the map in metres.
        float3 depth_axis = float3(view.clip_from_world[0][2], view.clip_from_world[1][2], view.clip_from_world[2][2]);
        float test_radius = (1.0 - light_local.z) / length(depth_axis) * light.soft_shadow_size;
        float2 tex_scale = test_radius / (view.texel_size * float2(shadow_map.GetSize(0u)));
        float2 min_tex_scale = calculate_uv_offset_scale_jimenez_fourteen(shadow_map, view.texel_size, 0.5);
        return sample_directional_soft_shadow(shadow_map, shadow_sampler, light_local, blocker_depth, tex_scale, min_tex_scale, frag_coord_xy, frame);
    }

    return sample_shadow_map(shadow_map, shadow_sampler, light_local.xy, blocker_depth);
}

float sample_directional_cascade(ShadowConstants constants, GpuDirectionalLight light, GpuCullView cascade, uint cascade_index, float4 frag_position, float3 surface_normal, float2 frag_coord_xy, uint frame)
{
    // The normal bias is scaled to the texel size. Bevy's extraction scales it by sqrt(2) for the worst-case diagonal
    // offset.
    float3 normal_offset = light.shadow_normal_bias * SQRT_2 * cascade.texel_size * surface_normal.xyz;
    float3 depth_offset = light.shadow_depth_bias * light.direction_to_light.xyz;
    float4 offset_position = float4(frag_position.xyz + normal_offset + depth_offset, frag_position.w);

    float4 light_local = world_to_directional_light_local(cascade, offset_position);
    if (light_local.w == 0.0)
        return 1.0;

    float visibility = sample_directional_view(get_cascade_map(constants, cascade_index), constants.sampler, light, cascade, light_local.xyz, light_local.z, frag_coord_xy, frame);
    if (cascade_index >= min(constants.far_caster_count, FAR_CASTER_MAP_COUNT) || visibility == 0.0)
        return visibility;

    // Magic: the casters farther towards the light than the cascade's near plane are in its far caster map alone. Each
    // of them is in front of each receiver of the cascade, so the depth of that plane tells a blocker, not the
    // receiver's depth.
    GpuCullView far_casters = constants.fitted[MAX_CASCADES_PER_LIGHT + cascade_index];
    float4 far_local = world_to_directional_light_local(far_casters, offset_position);
    if (far_local.w == 0.0)
        return visibility;

    return visibility * sample_directional_view(get_far_caster_map(constants, cascade_index), constants.sampler, light, far_casters, far_local.xyz, far_casters.extra, frag_coord_xy, frame);
}

// The cascades of the sun that the gem fitted on the GPU in this frame: the depth range that they split is this
// frame's, so a sudden move of the camera finds no surface past the last cascade. None before its passes are ready.
uint get_cascade_count(ShadowConstants constants)
{
    return min(constants.fitted_count, MAX_CASCADES_PER_LIGHT);
}

uint get_cascade_index(ShadowConstants constants, float view_z)
{
    uint count = get_cascade_count(constants);
    for (uint i = 0u; i < count; i = i + 1u)
    {
        if (view_z < constants.fitted[i].extra)
            return i;
    }
    return count;
}

public float fetch_directional_shadow(ShadowsRef shadows, GpuDirectionalLight light, float4 frag_position, float3 surface_normal, float view_z, float2 frag_coord_xy, uint frame)
{
    ShadowConstants constants = load_shadow_constants(shadows);
    uint count = get_cascade_count(constants);
    uint cascade_index = get_cascade_index(constants, view_z);
    if (cascade_index >= count)
        return 1.0;

    GpuCullView cascade = constants.fitted[cascade_index];
    float shadow = sample_directional_cascade(constants, light, cascade, cascade_index, frag_position, surface_normal, frag_coord_xy, frame);

    // Blend with the next cascade, if there is one.
    uint next_cascade_index = cascade_index + 1u;
    if (next_cascade_index < count)
    {
        float this_far_bound = cascade.extra;
        float next_near_bound = (1.0 - CASCADES_OVERLAP_PROPORTION) * this_far_bound;
        if (view_z >= next_near_bound)
        {
            GpuCullView next = constants.fitted[next_cascade_index];
            float next_shadow = sample_directional_cascade(constants, light, next, next_cascade_index, frag_position, surface_normal, frag_coord_xy, frame);
            shadow = lerp(shadow, next_shadow, (view_z - next_near_bound) / (this_far_bound - next_near_bound));
        }
    }
    return shadow;
}
