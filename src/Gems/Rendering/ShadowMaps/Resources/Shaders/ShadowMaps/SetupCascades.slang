// The cascades of the sun for a view, made on the GPU in the frame whose depth they fit: the bounds of Sample
// Distribution Shadow Maps (Lauritzen, Salvi and Lefohn, I3D 2011) as MJP's Shadows sample makes them on the GPU in
// Shadows/SetupShadows.hlsl (github.com/TheRealMJP/Shadows, MIT), with the logarithmic split of that file, and each
// cascade as Bevy's calculate_cascade, build_directional_light_cascades and get_frustum_corners make it
// (crates/bevy_light/src/cascade.rs and crates/bevy_camera/src/projection.rs, Bevy v0.20.1, MIT or Apache-2.0, used
// under MIT) (THIRD-PARTY-NOTICES.md). These are the only cascades of the sun: the CPU makes none.
//
// Changes from the sources:
// - Magic is left-handed with +Z forward, and its vectors are rows. So the frustum corners take positive view depths,
//   the light looks along its +Z, the near plane of a cascade is its smallest light-space z (Bevy's largest), and the
//   projection turns z around to keep the depth reversed. The matrices are the transposes of Bevy's. A thread makes
//   one cascade.
// - The light's rotation is the orthonormal basis of the direction that it shines in, as Magic's sun is a direction
//   alone. It is orthogonal and has no translation, as Bevy asks of it.
// - The near plane moves towards the sun by as far as the receivers' biases can move a receiver, and one texel more
//   (write_cascade), so that a receiver on it never gets in front of a caster that clamps to it, and by the caster
//   reach, as Godot's pancake_size does (_light_instance_setup_directional_shadow of
//   servers/rendering/renderer_scene_cull.cpp, Godot 4.5-stable, MIT).
// - It writes three things: the row of each cascade that the shading and the culling read (FittedCascade), and the view
//   row that each cascade's map draws with (GpuView), whose inverses are those of an orthographic cascade.
// - When the depth has no surface (the sky alone), it splits the static bounds of Bevy's calculate_cascade_bounds.
// - The far bound of the last fitted cascade is the maximum distance, so that the cascade holds the farthest surface.
module "ShadowMaps/SetupCascades";
import Core.Math;
import Core.Heap;
import Core.Pass;
import ForwardRendering.View;
import ForwardRendering.Lights;

static const uint MAX_CASCADES = 4u;

// The twin of CascadeSetup in ShadowMaps/GpuRows.cs, at the heap id of the pass header's x.
struct CascadeSetup
{
    // The nearest and the farthest view depth of this frame's depth, as two uints (ShadowMaps/DepthBounds.slang).
    BufferRef bounds;
    ArrayRef<FittedCascade> fitted;
    // The view row that each cascade's map draws with.
    uint4 view_rows;
    float4x4 world_from_view;
    float3 direction_to_light;
    float tan_half_fov;
    float aspect_ratio;
    float minimum_distance;
    float maximum_distance;
    float first_cascade_far_bound;
    float4 texture_sizes;
    uint cascade_count;
    // Unreal Engine's r.Shadow.RadiusThreshold: the part of a cascade's radius that a caster's radius must reach.
    float caster_radius_threshold;
    float overlap_proportion;
    float exposure;
    uint frame_count;
    // The camera's GpuView row and depth, and the light-space box of each cascade's samples.
    uint view;
    TextureRef depth;
    BufferRef partitions;
    // The sun's depth bias in metres and its normal bias in texels (ForwardRendering/Shadows.slang).
    float shadow_depth_bias;
    float shadow_normal_bias;
    // Metres that each near plane moves towards the sun, so that a caster within them keeps its own depth: Godot's
    // pancake_size.
    float caster_reach;
}

// Core.Math's GetOrthonormalBasis as a 4x4 rotation (LightViews.Orthonormalize).
float4x4 orthonormalize(float3 z_basis)
{
    float3x3 basis = GetOrthonormalBasis(z_basis);
    return float4x4(float4(basis[0], 0.0), float4(basis[1], 0.0), float4(basis[2], 0.0), float4(0.0, 0.0, 0.0, 1.0));
}

// The far bound of the cascade at index: the logarithmic split of the depth that the view sees, or the static bounds.
float far_bound(CascadeSetup setup, float nearest, float farthest, bool is_fitted, uint index)
{
    float count = float(setup.cascade_count);
    if (is_fitted)
        return nearest * pow(farthest / nearest, float(index + 1u) / count);

    // Bevy's calculate_cascade_bounds.
    if (setup.cascade_count == 1u)
        return setup.maximum_distance;

    float factor = pow(setup.maximum_distance / setup.first_cascade_far_bound, 1.0 / (count - 1.0));
    return setup.first_cascade_far_bound * pow(factor, float(index));
}

// Bevy's HalfSpace::new: the plane scaled so that its normal has a length of 1.
float4 to_half_space(float4 plane)
{
    return plane / length(plane.xyz);
}

// Writes the cascade at index from its light-space box, low to high, and the side of its square projection: its row
// and its map's view row. As Bevy's calculate_cascade, the near plane's centre is at whole texels and the projection
// keeps the depth reversed.
void write_cascade(CascadeSetup setup, uint index, float far, float4x4 world_from_light, float4x4 light_from_world, float3 low, float3 high, float diameter)
{
    float texture_size = setup.texture_sizes[index];
    float texel_size = diameter / texture_size;
    // The near plane goes towards the light by as far as a receiver's biases can move it, and one texel more. A caster
    // in front of the near plane clamps to its depth, 1, and so does the nearest receiver of a tight box. Its biases
    // then move it in front of the clamped caster, and the receiver reads as lit: at the top of a wall under a roof, the
    // sun lit a line through the roof. The biases are those of sample_directional_cascade in
    // ForwardRendering/Shadows.slang, with the normal bias's sqrt(2) for a diagonal offset.
    float normal_reach = (setup.shadow_normal_bias * sqrt(2.0) + 1.0) * texel_size;
    float near_z = low.z - setup.shadow_depth_bias - normal_reach - setup.caster_reach;
    // The near plane's centre at whole texels; near_z is the near plane, as the light looks along its +Z.
    float3 centre = float3(
        floor(0.5 * (low.x + high.x) / texel_size) * texel_size,
        floor(0.5 * (low.y + high.y) / texel_size) * texel_size,
        near_z);

    float4x4 cascade_from_world = light_from_world;
    cascade_from_world[3] = float4(-centre, 1.0);
    // The far plane goes away from the light by as far as the normal bias can move a receiver that faces away from it,
    // and one texel more, so that each receiver's depth stays above 0: the soft shadows divide by it.
    float far_z = high.z + normal_reach;
    // The left-handed orthographic projection at the centre, with reversed depth: 1 at the near plane, 0 at the far.
    float depth_scale = 1.0 / (far_z - near_z);
    float4x4 clip_from_cascade = float4x4(
        float4(2.0 / diameter, 0.0, 0.0, 0.0),
        float4(0.0, 2.0 / diameter, 0.0, 0.0),
        float4(0.0, 0.0, -depth_scale, 0.0),
        float4(0.0, 0.0, 1.0, 1.0));
    float4x4 clip_from_world = mul(cascade_from_world, clip_from_cascade);

    // The inverses of an orthographic cascade: the rotation back with the centre as its translation, and the
    // projection undone.
    float4x4 world_from_cascade = world_from_light;
    world_from_cascade[3] = float4(mul(float4(centre, 0.0), world_from_light).xyz, 1.0);
    float4x4 cascade_from_clip = float4x4(
        float4(diameter / 2.0, 0.0, 0.0, 0.0),
        float4(0.0, diameter / 2.0, 0.0, 0.0),
        float4(0.0, 0.0, -1.0 / depth_scale, 0.0),
        float4(0.0, 0.0, 1.0 / depth_scale, 1.0));

    // Bevy's Frustum::from_clip_from_world (FrustumPlanes.FromClipFromWorld), without the near plane, as Bevy tests the
    // casters of a cascade: a caster between the light and the near plane casts.
    float4 x = float4(clip_from_world[0][0], clip_from_world[1][0], clip_from_world[2][0], clip_from_world[3][0]);
    float4 y = float4(clip_from_world[0][1], clip_from_world[1][1], clip_from_world[2][1], clip_from_world[3][1]);
    float4 z = float4(clip_from_world[0][2], clip_from_world[1][2], clip_from_world[2][2], clip_from_world[3][2]);
    float4 w = float4(clip_from_world[0][3], clip_from_world[1][3], clip_from_world[2][3], clip_from_world[3][3]);

    FittedCascade row;
    row.clip_from_world = clip_from_world;
    row.planes[0] = to_half_space(w + x);
    row.planes[1] = to_half_space(w - x);
    row.planes[2] = to_half_space(w + y);
    row.planes[3] = to_half_space(w - y);
    row.planes[4] = float4(0.0, 0.0, 0.0, 1.0);
    row.planes[5] = to_half_space(z);
    row.texel_size = texel_size;
    row.far_bound = far;
    row.min_caster_radius = setup.caster_radius_threshold * texel_size * texture_size / 2.0;
    row.pad = 0.0;
    setup.fitted[index] = row;

    // The row that the cascade's map draws with: a light's view has no motion and no jitter (GpuView.CreateStill).
    GpuView view;
    view.clip_from_world = clip_from_world;
    view.unjittered_clip_from_world = clip_from_world;
    view.world_from_clip = mul(cascade_from_clip, world_from_cascade);
    view.world_from_view = world_from_cascade;
    view.view_from_world = cascade_from_world;
    view.clip_from_view = clip_from_cascade;
    view.view_from_clip = cascade_from_clip;
    view.prev_view_from_world = cascade_from_world;
    view.prev_clip_from_world = clip_from_world;
    view.prev_unjittered_clip_from_world = clip_from_world;
    view.prev_clip_from_view = clip_from_cascade;
    view.world_position = world_from_cascade[3].xyz;
    view.exposure = setup.exposure;
    view.viewport = float4(0.0, 0.0, texture_size, texture_size);
    view.frustum = { float4(0.0), float4(0.0), float4(0.0), float4(0.0), float4(0.0), float4(0.0) };
    view.jitter = float2(0.0);
    view.mip_bias = 0.0;
    view.frame_count = setup.frame_count;
    BufferRef view_row = { setup.view_rows[index] };
    view_row.Store<GpuView>(0u, view);
}

[shader("compute")]
[numthreads(4, 1, 1)]
public void cs_setup_cascades(uint3 id : SV_DispatchThreadID)
{
    CascadeSetup setup = LoadConstants<CascadeSetup>();
    uint index = id.x;
    if (index >= setup.cascade_count)
        return;

    // Sample Distribution Shadow Maps: the cascades split the depth that this frame's view sees. The nearest stays a
    // step under the farthest, so that the split has a range to split.
    float depth_min = asfloat(setup.bounds.Load<uint>(0u));
    float depth_max = asfloat(setup.bounds.Load<uint>(4u));
    bool is_fitted = depth_max > 0.0 && depth_max >= depth_min;
    float nearest = setup.minimum_distance;
    float farthest = setup.maximum_distance;
    if (is_fitted)
    {
        farthest = clamp(depth_max, setup.minimum_distance * 1.01, setup.maximum_distance);
        nearest = clamp(depth_min, setup.minimum_distance, farthest / 1.01);
    }

    float far = far_bound(setup, nearest, farthest, is_fitted, index);
    float near = index == 0u
        ? nearest
        : (1.0 - setup.overlap_proportion) * far_bound(setup, nearest, farthest, is_fitted, index - 1u);

    // It is very important to the numerical and thus visual stability of shadows that world_from_light has
    // orthogonal upper-left 3x3 and zero translation. The transpose is the inverse for orthogonal matrices.
    float4x4 world_from_light = orthonormalize(-setup.direction_to_light);
    float4x4 light_from_world = transpose(world_from_light);
    float4x4 light_from_camera = mul(setup.world_from_view, light_from_world);

    // Bevy's get_frustum_corners, in the order that calculate_cascade needs: the near plane's bottom right, top
    // right, top left and bottom left, then the far plane's.
    float a = near * setup.tan_half_fov;
    float b = far * setup.tan_half_fov;
    float r = setup.aspect_ratio;
    float3 corners[8] = {
        float3(a * r, -a, near), float3(a * r, a, near), float3(-a * r, a, near), float3(-a * r, -a, near),
        float3(b * r, -b, far), float3(b * r, b, far), float3(-b * r, b, far), float3(-b * r, -b, far),
    };

    // Bevy's calculate_cascade.
    float3 low = float3(1e30);
    float3 high = float3(-1e30);
    for (uint i = 0u; i < 8u; i++)
    {
        float3 corner = mul(float4(corners[i], 1.0), light_from_camera).xyz;
        low = min(low, corner);
        high = max(high, corner);
    }

    // The larger of the slice's far plane diagonal and body diagonal is the largest that the projection can be, and
    // its ceiling an integer, for the stability of the texel snap.
    float body_diagonal = dot(corners[0] - corners[6], corners[0] - corners[6]);
    float far_diagonal = dot(corners[4] - corners[6], corners[4] - corners[6]);
    float diameter = ceil(sqrt(max(body_diagonal, far_diagonal)));
    // The last fitted cascade holds each surface past its near bound, as the last cascade of MJP's Mesh.hlsl does: its
    // far bound is the farthest depth, which the shading finds again with other math. A surface there that came out a
    // little farther was past each cascade, and the sun lit it through a roof.
    float bound = is_fitted && index + 1u == setup.cascade_count ? setup.maximum_distance : far;
    write_cascade(setup, index, bound, world_from_light, light_from_world, low, high, diameter);
}

// The order-keeping uint of a float, so that an atomic min and max of uints is one of floats of any sign.
uint to_ordered(float value)
{
    uint bits = asuint(value);
    return (bits & 0x80000000u) != 0u ? ~bits : bits | 0x80000000u;
}

float3 from_ordered(uint3 bits)
{
    return asfloat(select((bits & 0x80000000u) != 0u, bits & 0x7FFFFFFFu, ~bits));
}

static const uint PARTITION_PIXEL_STEP = 2u;

// The tight partition bounds of Sample Distribution Shadow Maps (Lauritzen, Salvi and Lefohn, I3D 2011, section 4):
// each pixel of the camera's depth with a surface widens the light-space box of each cascade whose depth range holds
// it, the two cascades of a blend included. The box is six ordered uints for each cascade: the min x, y, z, then the max.
[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_partition_bounds(uint3 id : SV_DispatchThreadID)
{
    CascadeSetup setup = LoadConstants<CascadeSetup>();
    uint2 size;
    setup.depth.Get().GetDimensions(size.x, size.y);
    // Each PARTITION_PIXEL_STEP-th pixel, the twin of DepthPixelStep in Renderer.cs: tighten_cascades pads each box.
    // A surface one pixel thin that no sample reads can be outside the box of its cascade.
    uint2 pixel = id.xy * PARTITION_PIXEL_STEP;
    if (any(pixel >= size))
        return;

    float depth = setup.depth.Load(pixel, 0u).r;
    if (depth <= 0.0)
        return;

    GpuView view = LoadConstants<GpuView>(setup.view);
    float2 uv = (float2(pixel) + 0.5) / float2(size);
    float3 world = view.position_ndc_to_world(float3(uv_to_ndc(uv), depth));
    float view_z = view.position_world_to_view(world).z;
    float3 light = mul(float4(world, 1.0), transpose(orthonormalize(-setup.direction_to_light))).xyz;
    for (uint index = 0u; index < setup.cascade_count; index++)
    {
        float far = setup.fitted[index].far_bound;
        float near = index == 0u ? 0.0 : (1.0 - setup.overlap_proportion) * setup.fitted[index - 1u].far_bound;
        if (view_z < near || view_z >= far)
            continue;

        uint first = index * 24u;
        setup.partitions.InterlockedMin(first + 0u, to_ordered(light.x));
        setup.partitions.InterlockedMin(first + 4u, to_ordered(light.y));
        setup.partitions.InterlockedMin(first + 8u, to_ordered(light.z));
        setup.partitions.InterlockedMax(first + 12u, to_ordered(light.x));
        setup.partitions.InterlockedMax(first + 16u, to_ordered(light.y));
        setup.partitions.InterlockedMax(first + 20u, to_ordered(light.z));
    }
}

// Each cascade fitted again to the light-space box of its samples, as the tight partition bounds of Sample
// Distribution Shadow Maps, where the box is smaller than the frustum slice's. The box grows by the texels that the
// filter reads past a texel, as MJP's SetupShadows.hlsl grows its box by (size + 9) / size, and its side goes up to a
// sixteenth of a metre, as that file rounds its radius, so that the texel size holds while the box's samples change a
// little. A cascade that no sample falls in keeps the frustum slice's box.
[shader("compute")]
[numthreads(4, 1, 1)]
public void cs_tighten_cascades(uint3 id : SV_DispatchThreadID)
{
    CascadeSetup setup = LoadConstants<CascadeSetup>();
    uint index = id.x;
    if (index >= setup.cascade_count)
        return;

    // A box that no sample widened is empty: its min is still the largest order-keeping uint and its max the least.
    // The test is on the uints, as both turn into NaNs as floats, which no comparison finds: the cascade fitted to them
    // was all NaN, and so was the shadow of each pixel in it.
    uint first = index * 24u;
    uint3 low_bits = setup.partitions.Load<uint3>(first);
    uint3 high_bits = setup.partitions.Load<uint3>(first + 12u);
    if (any(high_bits < low_bits))
        return;

    float3 low = from_ordered(low_bits);
    float3 high = from_ordered(high_bits);

    float texture_size = setup.texture_sizes[index];
    float side = max(high.x - low.x, high.y - low.y) * (texture_size + 9.0) / texture_size;
    float diameter = max(ceil(side * 16.0) / 16.0, 1.0 / 16.0);
    // The slice's box is the largest that the cascade needs; a tighter one only where its samples are tighter.
    if (diameter >= setup.fitted[index].texel_size * texture_size)
        return;

    // The receivers' depth along the light bounds the map; a caster nearer the light clamps to its near plane.
    float4x4 world_from_light = orthonormalize(-setup.direction_to_light);
    float4x4 light_from_world = transpose(world_from_light);
    write_cascade(setup, index, setup.fitted[index].far_bound, world_from_light, light_from_world, low, high, diameter);
}
