// The cascades of the sun for a view, made on the GPU in the frame whose depth they fit: the static bounds of Bevy's
// calculate_cascade_bounds, each cascade fitted to the light-space box of its samples as the tight partition bounds of
// Sample Distribution Shadow Maps (Lauritzen, Salvi and Lefohn, I3D 2011) as MJP's Shadows sample makes them on the GPU
// in Shadows/SetupShadows.hlsl (github.com/TheRealMJP/Shadows, commit a83ce993, MIT), and each cascade as Bevy's
// calculate_cascade, build_directional_light_cascades and get_frustum_corners make it (crates/bevy_light/src/cascade.rs
// and crates/bevy_camera/src/projection.rs, Bevy v0.20.1, MIT or Apache-2.0, used under MIT) (THIRD-PARTY-NOTICES.md).
// These are the only cascades of the sun: the CPU makes none.
//
// Changes from the sources:
// - Magic is left-handed with +Z forward, and its vectors are rows. So the frustum corners take positive view depths,
//   the light looks along its +Z, the near plane of a cascade is its smallest light-space z (Bevy's largest), and the
//   projection turns z around to keep the depth reversed. The matrices are the transposes of Bevy's. A thread makes
//   one cascade.
// - The light's rotation is the orthonormal basis of the direction that it shines in, as Magic's sun is a direction
//   alone. It is orthogonal and has no translation, as Bevy asks of it.
// - The near plane moves towards the sun by as far as the receivers' biases can move a receiver, and one texel more
//   (write_cascade), so that a receiver on it never gets in front of a caster that clamps to it.
// - It writes two things: the row of each cascade that the shadow sampling (Cascades.slang) and the culling read
//   (GpuCullView), and the view row that each cascade's map draws with (GpuView), whose inverses are those of an
//   orthographic cascade.
// - The bounds do not follow the nearest and the farthest depth of the frame, as those of SDSM do. With the jitter of
//   the temporal anti-aliasing, a far surface that shows between leaves in some frames and not in others moved each
//   split, and each shadow edge with it, from frame to frame.
// - The camera's view keeps the maps of its far cascades across frames (KeepSunMaps). Each
//   draws again in its turn, every other frame, with a fit that is wider than the fit of the frame, and at once
//   when it does not hold the fit of the frame or the sun turned. The surfaces step reads each map with the matrix
//   that drew it. This is Magic's own, with no source.
module "CascadedShadows/SetupCascades";
import Magic.Core.Math;
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import DeferredRendering.Culling.CullView;
import CascadedShadows.Cascades;

// Metres from the camera to the near bound of the first cascade's split: Bevy's minimum_distance. The tight fit
// (ComputePartitionBounds) and the shading still give the nearer surfaces to the first cascade.
static const float MINIMUM_DISTANCE = 0.1;

// Metres from the camera to the far bound of the first cascade. The bounds of the cascades between it and the maximum
// distance grow by the same factor each.
static const float FIRST_CASCADE_FAR_BOUND = 10.0;

// The least radius of a caster's bounding sphere, as a part of the radius of a cascade, at which it casts in that
// cascade, as Unreal Engine's r.Shadow.RadiusThreshold. Smaller casters cast in the near cascades and not in the far
// ones, so a small prop stops casting at a distance while a tree and the terrain cast to the horizon.
static const float CASTER_RADIUS_THRESHOLD = 0.01;

// The frames between two turns of a kept map: the count of kept maps (KeptSunViewCount in Renderer.cs), so that one
// kept map draws in each frame. With the two far cascades, each draws every other frame.
// Source: staggered updates of the far cascades, as Crysis 2 shipped them ("Far cascades are updated every other
// frame"), from Angelo Pesce, "Stable Cascaded Shadow Maps - Ideas", C0DE517E, 27 March 2011,
// http://c0de517e.blogspot.com/2011/03/stable-cascaded-shadow-maps-ideas.html; and the staggered reuse of cascade
// depths of Unreal Engine (r.Shadow.CSMShadowDepthReuse, "Directional Lights in Unreal Engine"), whose cascades do
// not all update in the same frame. No code is ported.
// Magic: a kept map also draws out of its turn when its fit no longer covers the fit of this frame, or the sun turned
// (KeepSunMaps), and its fit is wider than the cascade's and snapped to its texels (create_kept_fit).
static const uint KEPT_MAP_TURN = 2u;

// The fit of one cascade of the sun, in the light's space: the centre and the side of its square, and the depth of its
// near and far planes along the light. Its size is the twin of SunViewFitBytes in Renderer.cs.
struct SunViewFit
{
    float2 centre;
    float diameter;
    float near_z;
    float far_z;
    float3 pad;
}

// The fit that a kept map was drawn with, and the direction to the sun then. Its size is the twin of KeptFitBytes in
// Renderer.cs.
struct KeptFit
{
    SunViewFit fit;
    float3 direction_to_light;
    float pad;
}

// The two rows of one view of the sun: the row that the shadow sampling and the culling read, and the view row that
// its map draws with.
struct ViewRows
{
    GpuCullView row;
    GpuView view;
}

// The twin of SetupCascadesConstants in SetupCascadesConstants.cs, at the heap id of the pass header's x.
struct SetupCascadesConstants
{
    // The row of each cascade, with its far bound in extra.
    ArrayRef<GpuCullView> fitted;
    // The view row that each cascade's map draws with.
    uint4 view_rows;
    float4x4 world_from_view;
    float3 direction_to_light;
    float tan_half_fov;
    float aspect_ratio;
    float maximum_distance;
    float4 texture_sizes;
    uint cascade_count;
    float exposure;
    uint frame_count;
    // The camera's GpuView row and depth, and the light-space box of each cascade's samples.
    uint view;
    TextureRef depth;
    BufferRef partitions;
    // The sun's depth bias in metres and its normal bias in texels (CascadedShadows/Cascades.slang).
    float shadow_depth_bias;
    float shadow_normal_bias;
    // The fit of each cascade in this frame.
    ArrayRef<SunViewFit> fits;
    // How many times wider than its view's fit a kept map is, with as many times more texels along an edge.
    float kept_map_growth;
    // The fit that each kept map was drawn with, kept across frames.
    ArrayRef<KeptFit> kept_fits;
    // The rows of the sun's views that the surfaces step reads: the fitted rows of the first views, then the rows that
    // the kept maps were drawn with.
    ArrayRef<GpuCullView> shading_rows;
    // The arguments of the draw that clears a kept map, then its count for each kept map.
    BufferRef clears;
    // The first view of the sun whose map is kept, and a bit for each kept map that lacks what it was drawn with.
    uint first_kept_view;
    uint stale_kept_maps;
}

// Core.Math's GetOrthonormalBasis as a 4x4 rotation (LightViews.Orthonormalize).
float4x4 orthonormalize(float3 z_basis)
{
    float3x3 basis = GetOrthonormalBasis(z_basis);
    return float4x4(float4(basis[0], 0.0), float4(basis[1], 0.0), float4(basis[2], 0.0), float4(0.0, 0.0, 0.0, 1.0));
}

// The far bound of the cascade at index: Bevy's calculate_cascade_bounds.
float get_far_bound(SetupCascadesConstants setup, uint index)
{
    if (setup.cascade_count == 1u)
        return setup.maximum_distance;

    float factor = pow(setup.maximum_distance / FIRST_CASCADE_FAR_BOUND, 1.0 / (float(setup.cascade_count) - 1.0));
    return FIRST_CASCADE_FAR_BOUND * pow(factor, float(index));
}

// Bevy's HalfSpace::new: the plane scaled so that its normal has a length of 1.
float4 to_half_space(float4 plane)
{
    return plane / length(plane.xyz);
}

// The rows of one view of the sun over a cascade's box: the row of the view that the shadow sampling and the culling
// read, with an extra of 0, and the view row that its map draws with. The view is a square of the side diameter
// around centre_xy, from near_z to far_z along the light. As Bevy's calculate_cascade, the projection keeps the depth
// reversed.
ViewRows create_view_rows(SetupCascadesConstants setup, float texture_size, float2 centre_xy, float near_z,
    float far_z, float diameter, float4x4 world_from_light, float4x4 light_from_world)
{
    // near_z is the near plane, as the light looks along its +Z.
    float3 centre = float3(centre_xy, near_z);
    float4x4 cascade_from_world = light_from_world;
    cascade_from_world[3] = float4(-centre, 1.0);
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

    // Bevy's ViewFrustum::from_clip_from_world (GpuFrustum.FromClipFromWorld), without the near plane, as Bevy tests the
    // casters of a cascade: a caster between the light and the near plane casts.
    float4 x = float4(clip_from_world[0][0], clip_from_world[1][0], clip_from_world[2][0], clip_from_world[3][0]);
    float4 y = float4(clip_from_world[0][1], clip_from_world[1][1], clip_from_world[2][1], clip_from_world[3][1]);
    float4 z = float4(clip_from_world[0][2], clip_from_world[1][2], clip_from_world[2][2], clip_from_world[3][2]);
    float4 w = float4(clip_from_world[0][3], clip_from_world[1][3], clip_from_world[2][3], clip_from_world[3][3]);

    GpuCullView row;
    row.clip_from_world = clip_from_world;
    row.planes[0] = to_half_space(w + x);
    row.planes[1] = to_half_space(w - x);
    row.planes[2] = to_half_space(w + y);
    row.planes[3] = to_half_space(w - y);
    row.planes[4] = float4(0.0, 0.0, 0.0, 1.0);
    row.planes[5] = to_half_space(z);
    row.texel_size = diameter / texture_size;
    row.extra = 0.0;
    row.min_radius = CASTER_RADIUS_THRESHOLD * diameter / 2.0;
    row.is_skipped = 0u;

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
    view.render_scale = 1.0;
    view.is_light_view = 1u;
    ViewRows rows = { row, view };
    return rows;
}

// Stores a view row at the heap id view_row.
void store_view(uint view_row, GpuView view)
{
    BufferRef view_buffer = { view_row };
    view_buffer.Store<GpuView>(0u, view);
}

// Writes the cascade at index from its light-space box, low to high, and the side of its square projection: its row,
// its map's view row and its fit (KeepSunMaps). As Bevy's calculate_cascade, the near plane's centre is at whole
// texels.
void write_cascade(
    SetupCascadesConstants setup, uint index, float far, float4x4 world_from_light, float4x4 light_from_world,
    float3 low, float3 high, float diameter)
{
    float texture_size = setup.texture_sizes[index];
    float texel_size = diameter / texture_size;
    // The near plane goes towards the light by as far as a receiver's biases can move it, and one texel more. A caster
    // in front of the near plane clamps to its depth, 1, and so does the nearest receiver of a tight box. Its biases
    // then move it in front of the clamped caster, and the receiver reads as lit: at the top of a wall under a roof,
    // the sun lit a line through the roof. The biases are those of sample_directional_cascade in
    // CascadedShadows/Cascades.slang, with the normal bias's sqrt(2) for a diagonal offset.
    float normal_reach = (setup.shadow_normal_bias * Sqrt2 + 1.0) * texel_size;
    float near_z = low.z - setup.shadow_depth_bias - normal_reach;
    // The far plane goes away from the light by as far as the normal bias can move a receiver that faces away from it,
    // and one texel more, so that each receiver's depth stays above 0, the far plane.
    float far_z = high.z + normal_reach;
    float2 centre = floor(0.5 * (low.xy + high.xy) / texel_size) * texel_size;

    ViewRows rows = create_view_rows(setup, texture_size, centre, near_z, far_z, diameter, world_from_light,
        light_from_world);
    store_view(setup.view_rows[index], rows.view);
    GpuCullView row = rows.row;
    row.extra = far;
    setup.fitted[index] = row;
    SunViewFit fit = { centre, diameter, near_z, far_z, float3(0.0) };
    setup.fits[index] = fit;
}

[shader("compute")]
[numthreads(4, 1, 1)]
public void SetupCascades(uint3 id : SV_DispatchThreadID)
{
    SetupCascadesConstants setup = LoadConstants<SetupCascadesConstants>();
    uint index = id.x;
    if (index >= setup.cascade_count)
        return;

    float far = get_far_bound(setup, index);
    float near = index == 0u
        ? MINIMUM_DISTANCE
        : (1.0 - CASCADES_OVERLAP_PROPORTION) * get_far_bound(setup, index - 1u);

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
    write_cascade(setup, index, far, world_from_light, light_from_world, low, high, diameter);

    // The cascade's box of the partition bounds starts empty: its min at the largest order-keeping uint and its max
    // at the least (ComputePartitionBounds).
    setup.partitions.Store<uint3>(index * 24u, uint3(0xFFFFFFFFu));
    setup.partitions.Store<uint3>(index * 24u + 12u, uint3(0u));
}

// The order-keeping uint of a float, so that an atomic min and max of uints is one of floats of any sign.
uint to_ordered(float value)
{
    uint bits = asuint(value);
    return (bits & 0x80000000u) != 0u ? ~bits : bits | 0x80000000u;
}

// The floats of three order-keeping uints: to_ordered undone.
float3 to_float(uint3 bits)
{
    return asfloat(select((bits & 0x80000000u) != 0u, bits & 0x7FFFFFFFu, ~bits));
}

static const uint PARTITION_PIXEL_STEP = 2u;

// The tight partition bounds of Sample Distribution Shadow Maps (Lauritzen, Salvi and Lefohn, I3D 2011, section 4):
// each pixel of the camera's depth with a surface widens the light-space box of each cascade whose depth range holds
// it, the two cascades of a blend included. The box is six ordered uints for each cascade: the min x, y, z, then the
// max.
// The light's rotation, made once for each group of threads and not for each pixel: it is the same for the frame.
groupshared float4x4 g_light_from_world;

[shader("compute")]
[numthreads(8, 8, 1)]
public void ComputePartitionBounds(uint3 id : SV_DispatchThreadID, uint group_index : SV_GroupIndex)
{
    SetupCascadesConstants setup = LoadConstants<SetupCascadesConstants>();
    if (group_index == 0u)
        g_light_from_world = transpose(orthonormalize(-setup.direction_to_light));

    GroupMemoryBarrierWithGroupSync();
    uint2 size = setup.depth.GetSize(0u);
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
    float3 light = mul(float4(world, 1.0), g_light_from_world).xyz;
    for (uint index = 0u; index < setup.cascade_count; index++)
    {
        float far = setup.fitted[index].extra;
        float near = index == 0u ? 0.0 : (1.0 - CASCADES_OVERLAP_PROPORTION) * setup.fitted[index - 1u].extra;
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
public void TightenCascades(uint3 id : SV_DispatchThreadID)
{
    SetupCascadesConstants setup = LoadConstants<SetupCascadesConstants>();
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

    float3 low = to_float(low_bits);
    float3 high = to_float(high_bits);

    float texture_size = setup.texture_sizes[index];
    float side = max(high.x - low.x, high.y - low.y) * (texture_size + 9.0) / texture_size;
    float diameter = max(ceil(side * 16.0) / 16.0, 1.0 / 16.0);
    // The slice's box is the largest that the cascade needs; a tighter one only where its samples are tighter.
    if (diameter >= setup.fitted[index].texel_size * texture_size)
        return;

    // The receivers' depth along the light bounds the map; a caster nearer the light clamps to its near plane.
    float4x4 world_from_light = orthonormalize(-setup.direction_to_light);
    float4x4 light_from_world = transpose(world_from_light);
    write_cascade(setup, index, setup.fitted[index].extra, world_from_light, light_from_world, low, high, diameter);
}

// Whether the fit kept serves the fit wanted: its square and its depth range hold those of the fit wanted, and its
// texels are at most kept_map_growth times coarser than those of a kept map of the fit wanted. A map of a far larger
// fit has its texels, and the levels of detail and the least radius of its casters, for that fit.
bool can_reuse_fit(SetupCascadesConstants setup, SunViewFit kept, SunViewFit wanted)
{
    float2 reach = abs(wanted.centre - kept.centre) + 0.5 * wanted.diameter;
    return all(reach <= 0.5 * kept.diameter) && wanted.near_z >= kept.near_z && wanted.far_z <= kept.far_z
        && kept.diameter <= wanted.diameter * setup.kept_map_growth * setup.kept_map_growth;
}

// The fit of a kept map with kept_size texels along an edge, around the fit wanted: kept_map_growth times wider, as
// far again along the light, and its centre at whole texels of the kept map.
SunViewFit create_kept_fit(SetupCascadesConstants setup, SunViewFit wanted, float kept_size)
{
    SunViewFit kept = wanted;
    kept.diameter = wanted.diameter * setup.kept_map_growth;
    float margin = 0.5 * (kept.diameter - wanted.diameter);
    float snap = kept.diameter / kept_size;
    kept.centre = floor(wanted.centre / snap) * snap;
    kept.near_z = wanted.near_z - margin;
    kept.far_z = wanted.far_z + margin;
    return kept;
}

// The sun's maps that the camera's view keeps across frames: its far cascades. A kept map draws again in its turn,
// every other frame, when it lacks what it was drawn with, when its fit does not serve the fit of this frame
// (can_reuse_fit), and when the sun turned by more than a texel across its depth. Its fit is then the fit of this
// frame, wider (create_kept_fit). The pass writes the culling's row of each kept map: its fit's row in a frame that
// draws it, and else a row that the culling skips. It writes the rows that the surfaces step reads: the fitted row of
// each first view, and the row of the fit that drew each kept map, with the far bound of this frame's cascade. And it
// writes the count of the draw that clears each kept map: 1 in a frame that draws it.
[shader("compute")]
[numthreads(4, 1, 1)]
public void KeepSunMaps(uint3 id : SV_DispatchThreadID)
{
    SetupCascadesConstants setup = LoadConstants<SetupCascadesConstants>();
    uint index = id.x;
    if (index >= setup.cascade_count)
        return;

    // The arguments of the draw that clears a map: one triangle over the whole map.
    if (index == 0u)
        setup.clears.Store<uint4>(0u, uint4(3u, 1u, 0u, 0u));

    if (index < setup.first_kept_view)
    {
        setup.shading_rows[index] = setup.fitted[index];
        return;
    }

    uint slot = index - setup.first_kept_view;
    float kept_size = setup.texture_sizes[index] * setup.kept_map_growth;
    SunViewFit wanted = setup.fits[index];
    KeptFit kept = setup.kept_fits[slot];
    float kept_texel = kept.fit.diameter / kept_size;
    float turn = length(setup.direction_to_light - kept.direction_to_light);
    bool has_sun_turned = turn * (kept.fit.far_z - kept.fit.near_z) > kept_texel;
    bool is_drawn = ((setup.stale_kept_maps >> slot) & 1u) != 0u
        || setup.frame_count % KEPT_MAP_TURN == slot
        || !can_reuse_fit(setup, kept.fit, wanted)
        || has_sun_turned;
    if (is_drawn)
    {
        kept.fit = create_kept_fit(setup, wanted, kept_size);
        kept.direction_to_light = setup.direction_to_light;
        setup.kept_fits[slot] = kept;
    }

    float4x4 world_from_light = orthonormalize(-kept.direction_to_light);
    float4x4 light_from_world = transpose(world_from_light);
    ViewRows rows = create_view_rows(setup, kept_size, kept.fit.centre, kept.fit.near_z, kept.fit.far_z,
        kept.fit.diameter, world_from_light, light_from_world);
    GpuCullView row = rows.row;
    // The casters as small as those of the fit of this frame cast, as its map has as many texels for each metre.
    row.min_radius = CASTER_RADIUS_THRESHOLD * kept.fit.diameter / setup.kept_map_growth / 2.0;
    // The cascade holds the surfaces of this frame's split, which its map holds.
    row.extra = setup.fitted[index].extra;
    if (is_drawn)
        store_view(setup.view_rows[index], rows.view);

    setup.shading_rows[index] = row;
    row.is_skipped = is_drawn ? 0u : 1u;
    setup.fitted[index] = row;
    setup.clears.Store<uint>(16u + 4u * slot, is_drawn ? 1u : 0u);
}

// The pixel stage of the draw that clears a kept map. It writes no colour, and the depth of its triangle, 0, is the
// far plane.
[shader("pixel")]
public void ClearKeptMapPixel()
{
}
