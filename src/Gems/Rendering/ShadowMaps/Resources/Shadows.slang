// The shadows of the maps of the point, spot and rect lights, which the pass of the surfaces' shadows fetches
// (ShadowMaps/SurfaceShadows.slang): a port of the point and spot lights of Bevy's
// crates/bevy_pbr/src/render/shadows.wesl and of the cube filters of shadow_sampling.wesl, Bevy v0.20.1, MIT or
// Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md). The 2D filters of shadow_sampling.wesl are in
// DeferredRendering/ShadowSampling.slang. Bevy's orthonormalize (crates/bevy_render/src/maths.wesl) is
// GetOrthonormalBasis of Core/Math.slang, and its interleaved_gradient_noise and the taps of its spiral (SpiralOffsets,
// of crates/bevy_pbr/src/render/utils.wesl) are in Core/Noise.slang.
//
// Changes from the source:
// - Magic has no cube textures, no texture arrays and no comparison samplers. So each shadow view has a 2D depth
//   texture of its own, and the constants hold the heap id of each: for each clustered light its six cube faces or
//   its spot map. A light that has no map (beyond the gem's count) is unshadowed.
// - The cube filters read each face with the 2x2 gather of sample_shadow_map_hardware
//   (DeferredRendering/ShadowSampling.slang), as Magic has no comparison samplers.
// - A point light's lookup picks its cube face and the texel on it with the face selection of cubemap_uv
//   (crates/bevy_pbr/src/render/pbr_lighting.wesl) and the layout of the faces as Bevy draws them (CUBE_MAP_FACES).
//   This is the hardware cube layout, which differs from cubemap_uv's sky layout on the -Z face. The 2x2 gather
//   clamps at the edge of a face, where the hardware cube filter reads across into the next face.
// - Magic is left-handed with +Z forward. Bevy flips z before it samples a cube (flip_z), as cubes are left-handed;
//   Magic's light-space vector is already left-handed, so it is used as it is. A light's view z is positive in front,
//   where Bevy's is negative, so fetch_spot_shadow uses z where Bevy uses -z, and the spot light's view looks along
//   its direction, not against it.
// - Bevy scales each light's shadow_normal_bias as it extracts the light: by the texel size at 1 m and by sqrt(2) for
//   the worst-case diagonal. Magic's light rows hold the bias unscaled, so the fetch functions apply that scale, with
//   the texel size from the size of the light's own map.
// - Only Bevy's default filter, ShadowFilteringMethod::Gaussian, is ported: Castano '13 of ShadowSampling for spot
//   lights, and the Gaussian over the 8 D3D sample points for point lights. PCSS takes the path of
//   SHADOW_FILTER_METHOD_TEMPORAL: the noise of random_rotation_matrix turns with the frame count, and the temporal
//   anti-aliasing takes the mean of the frames.
// - The lights and the maps are passed in, as Magic reads them from the heap, and the loops over the 8 samples are
//   loops, not 8 written-out lines.
// - Each sample of a point light's PCSS compares with the depth of the receiver's plane along its own direction
//   (get_receiver_plane_depth), not with the receiver's one depth: the receiver plane depth bias of Isidoro 2006, as
//   MJP's Shadows sample does it for cascades.
// - A rect light casts a shadow, which Bevy's does not: fetch_point_shadow takes it as a point light at the centre of
//   its rectangle. Its soft_shadow_size is the radius of a disc with the area of the rectangle, and its cube face
//   projection comes from get_cube_face_projection of DeferredRendering/Lights.slang, as its row holds its rotation in
//   light_custom_data. The soft shadow of a large rectangle lets a little light under a wall that stands on a floor:
//   the filter is as wide as the disc's penumbra, and its low samples read the lit floor in front of the wall.
// - The PCSS of a point light differs from Bevy's sample_shadow_cubemap_pcss in five more places, each Magic's own:
//   - the taps of its blocker search turn with the same noise as its filter, where Bevy's do not turn;
//   - with no blocker it returns 1 (lit) at once, and skips the filter;
//   - the penumbra is 2 * light_size * (receiver - blocker) / blocker, the formula of Bevy's 2D
//     sample_shadow_map_pcss (Fernando 2005), without POINT_SHADOW_SCALE;
//   - the scale of the filter is clamped to at most 1 (a cone of about 47 degrees);
//   - the depth bias is clamped to half the distance from the light.
module "ShadowMaps/Shadows";
import Magic.Core.Noise;
import Magic.Core.Math;
import Magic.Core.Heap;
import Magic.Core.Pass;
import DeferredRendering.Lights;
import DeferredRendering.ShadowSampling;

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

// The twin of ShadowConstants in ShadowConstants.cs: what the pass of the surfaces' shadows reads of the shadow maps.
public struct ShadowConstants
{
    // Linear and clamped: the gathers of the comparisons and the depth of the blocker search.
    public SamplerRef sampler;
    // A row for each clustered light, by its index.
    public ArrayRef<GpuShadowLight> lights;
}

// Numbers that Bevy v0.20.1 took by trial and error, as its comment says
// (crates/bevy_pbr/src/render/shadow_sampling.wesl and shadows.wesl; the notice of the gem lists the port).
static const float SPOT_SHADOW_TEXEL_SIZE = 0.0134277345;
static const float POINT_SHADOW_SCALE = 0.003;
static const float POINT_SHADOW_TEMPORAL_OFFSET_SCALE = 0.5;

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

// The depth map of a face of a point light's cube. It picks one item of the array that the shader holds by value, with
// a loop that is unrolled, so each index into the array is a constant. An index that is known only as the shader runs
// makes the compiler keep the whole array in memory for each pixel, which makes the shading slow.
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

// The lookup of a point light's cube: the face that the direction points at, compared with 2x2 PCF.
float sample_shadow_cubemap_hardware(GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth)
{
    CubeFaceUv face = cube_face_uv(light_local);
    return sample_shadow_map_hardware(get_face_map(maps, face.face), shadow_sampler, face.uv, depth);
}

/// Performs one sample of the blocker search. This variation of the blocker
/// search function is for point and spot lights.
float2 search_for_blockers_in_shadow_cubemap_hardware(
    GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth)
{
    CubeFaceUv face = cube_face_uv(light_local);
    return search_for_blockers_in_shadow_map_hardware(get_face_map(maps, face.face), shadow_sampler, face.uv, depth);
}

float sample_shadow_cubemap_at_offset(
    float2 position, float coeff, float3 x_basis, float3 y_basis, GpuShadowLight maps, SamplerRef shadow_sampler,
    float3 light_local, float depth)
{
    return sample_shadow_cubemap_hardware(
        maps, shadow_sampler, light_local + position.x * x_basis + position.y * y_basis, depth) * coeff;
}

/// This more or less does what Castano13 does, but in 3D space. Castano13 is
/// essentially an optimized 2D Gaussian filter that takes advantage of the
/// bilinear filtering hardware to reduce the number of samples needed. This
/// trick doesn't apply to cubemaps, so we manually apply a Gaussian filter over
/// the standard 8xMSAA pattern instead.
float sample_shadow_cubemap_gaussian(
    GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float depth, float scale,
    float distance_to_light)
{
    // Create an orthonormal basis so we can apply a 2D sampling pattern to a
    // cubemap.
    float3x3 basis = GetOrthonormalBasis(normalize(light_local)) * scale * distance_to_light;

    float sum = 0.0;
    [unroll]
    for (uint i = 0u; i < 8u; i++)
        sum += sample_shadow_cubemap_at_offset(
            D3D_SAMPLE_POINT_POSITIONS[i], D3D_SAMPLE_POINT_COEFFS[i], basis[0], basis[1], maps, shadow_sampler,
            light_local, depth);
    return sum;
}

// Bevy's SHADOW_FILTER_METHOD_GAUSSIAN, its default.
float sample_shadow_cubemap(
    GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float distance_to_light, float depth)
{
    return sample_shadow_cubemap_gaussian(
        maps, shadow_sampler, light_local, depth, POINT_SHADOW_SCALE, distance_to_light);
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
float sample_shadow_cubemap_pcss(
    GpuShadowLight maps, SamplerRef shadow_sampler, float3 light_local, float distance_to_light, float depth,
    float light_size, float3 surface_normal, float4 projection, float2 frag_coord_xy, uint frame)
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
        blockers += search_for_blockers_in_shadow_cubemap_hardware(
            maps, shadow_sampler, direction,
            get_receiver_plane_depth(direction, light_local, surface_normal, projection, depth));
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
        sum += sample_shadow_cubemap_hardware(
            maps, shadow_sampler, direction,
            get_receiver_plane_depth(direction, light_local, surface_normal, projection, depth)) * 0.125;
    }
    return sum;
}

public float fetch_point_shadow(
    ShadowsRef shadows, uint light_id, GpuLight light, float4 frag_position, float3 surface_normal,
    float2 frag_coord_xy, uint frame)
{
    if (shadows.id == 0u)
        return 1.0;

    ShadowConstants constants = LoadConstants<ShadowConstants>(shadows.id);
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
    float shadow_normal_bias = light.shadow_normal_bias * (2.0 / float(maps.faces[0].GetSize(0u).x)) * Sqrt2;

    // The normal bias here is already scaled by the texel size at 1 world unit from the light.
    // The texel size increases proportionally with distance from the light so multiplying by
    // distance to light scales the normal bias to the texel size at the fragment distance.
    float3 normal_offset = shadow_normal_bias * distance_to_light * surface_normal.xyz;
    // Magic: the bias moves the point toward the light, never past half the way to it. A surface nearer to the light
    // than twice the bias, such as a lantern's glass round its flame, would else be moved onto the light, where the
    // largest axis below is 0 and the depth divides by it into an infinity or a NaN.
    float3 depth_offset = min(light.shadow_depth_bias, 0.5 * length(surface_to_light))
        * normalize(surface_to_light.xyz);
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
        return sample_shadow_cubemap_pcss(
            maps, constants.sampler, frag_ls, distance_to_light, depth, light.soft_shadow_size, surface_normal,
            projection, frag_coord_xy, frame);

    // Do the lookup, using PCF and comparison.
    return sample_shadow_cubemap(maps, constants.sampler, frag_ls, distance_to_light, depth);
}

public float fetch_spot_shadow(
    ShadowsRef shadows, uint light_id, GpuLight light, float4 frag_position, float3 surface_normal, float near_z,
    float2 frag_coord_xy, uint frame)
{
    if (shadows.id == 0u)
        return 1.0;

    ShadowConstants constants = LoadConstants<ShadowConstants>(shadows.id);
    TextureRef shadow_map = constants.lights[light_id].faces[0];
    if (shadow_map.id == 0u)
        return 1.0;

    float3 surface_to_light = light.position_radius.xyz - frag_position.xyz;

    // construct the light view matrix
    float3 spot_dir = light.get_spot_direction();

    // Bevy's extraction scales the normal bias: by the texel size of the map at 1 world unit from the light,
    // 2 * tan(outer angle) / its width, and by sqrt(2) for the worst-case diagonal offset.
    float shadow_normal_bias = light.shadow_normal_bias
        * (2.0 * light.spot_light_tan_angle / float(shadow_map.GetSize(0u).x)) * Sqrt2;

    // Magic's view matrix z axis is the spot's direction, where Bevy's is the reverse of transform.forward().
    float3 fwd = spot_dir;
    float distance_to_light = dot(-fwd, surface_to_light);
    float3 offset_position = -surface_to_light + (light.shadow_depth_bias * normalize(surface_to_light))
        + (surface_normal.xyz * shadow_normal_bias) * distance_to_light;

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
        return sample_shadow_map_pcss(
            shadow_map, constants.sampler, shadow_uv, depth, frag_coord_xy, frame, SPOT_SHADOW_TEXEL_SIZE,
            light.soft_shadow_size);

    return sample_shadow_map(shadow_map, constants.sampler, shadow_uv, depth);
}
