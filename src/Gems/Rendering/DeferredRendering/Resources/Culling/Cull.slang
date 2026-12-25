// GPU instance culling for each view, with two-phase occlusion culling, and the indirect draws of what it keeps. A
// port of Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md):
// - crates/bevy_pbr/src/render/mesh_preprocess.wesl: view_frustum_intersects_obb, and main as the early and the late
//   culling of the main view and the culling of the views of the lights.
// - crates/bevy_render/src/occlusion_culling/mesh_preprocess_types.wesl: IndirectParametersIndexed.
// - crates/bevy_render/src/maths.wesl: sphere_intersects_plane_half_space.
// - crates/bevy_pbr/src/render/build_indirect_params.wesl: main, as BuildIndirectParameters, for the indexed draws
//   with MULTI_DRAW_INDIRECT_COUNT_SUPPORTED.
// - crates/bevy_pbr/src/render/reset_indirect_batch_sets.wesl: in C#, as a clear of the counts each frame.
//
// Changes from the source:
// - Magic is left-handed with +Z forward, so a view z is positive in front of the camera. The occlusion test keeps
//   the least view z of the corners and clamps it to at least the near plane, where Bevy keeps the greatest and
//   clamps it to at most -near. The vectors are rows: a point goes to the world as mul(float4(p, 1), world_from_local),
//   and row i of world_from_local is Bevy's column i.
// - The instances of one mesh in one batch, at one level of detail, draw as one indirect draw, as Bevy's bins of one
//   mesh draw with an instance count. Its draw is a key: the first draw of the instance's draw group (its batch and
//   its mesh, which Core places, a draw for each level of detail of the mesh) plus the level. The culling counts each
//   kept instance into its key's count with an atomic, as Bevy's preprocess counts into
//   indirect_parameters_metadata, and keeps the instance's key and place.
//   Then BuildIndirectParameters, Bevy's build_indirect_params, writes the draw of each key that kept an instance,
//   its instance count and the first of its slots, and ScatterInstances writes each kept instance into its slot. As
//   Bevy's MULTI_DRAW_INDIRECT_COUNT_SUPPORTED path, a key with no instance writes no draw: the draws of a batch are
//   packed from its first draw on, and the batch's count is how many it wrote, which the indirect count draws read.
//   Bevy appends with an atomic in each batch set, in no fixed order. Here one group of each batch and list packs its
//   draws in the order of their keys, with a prefix sum over the keys (the naive scan, Algorithm 1 of GPU Gems 3,
//   chapter 39, "Parallel Prefix Sum (Scan) with CUDA", Harris, Sengupta and Owens). So two surfaces at the same depth
//   draw in the same order each frame, and the one drawn last wins the same pixels each frame. A slot holds the index
//   of an instance and its fade, which the vertex stage reads at its instance id. Bevy's slots are its per-view mesh
//   uniforms, laid out on the CPU for each bin's capacity; here each batch's slots are laid out on the CPU, two for
//   each of its instances (from 2 * GpuBatch.first_slot), and a key's slots follow those of the keys before it in its
//   batch. The early, late and
//   main metadata counts and the indexed and non-indexed split are not needed.
// - A late work item is the index of an instance alone, as the instance names its batch. Its count is the first word
//   of the work items, not a field of LatePreprocessWorkItemIndirectParameters: the late pass reads the count as a
//   storage buffer and the dispatch as an indirect buffer, and the render graph keeps one access for each buffer in a
//   pass. So that struct has no work_item_count and no pad.
// - An instance near a switch of its level of detail or to its proxy keeps both picks, each in its own key, and each
//   slot holds the instance's share of the pixels: a cross-fade that Bevy's visibility ranges do with a dither in the
//   pixel stage (IsFadedOut in Shading/Mesh.slang). The share goes from the finer pick to the coarser one over
//   FADE_RATIO past the switch. Only the prepass batches fade, as only their pixel stages test the fade.
// - The late culling does not test the frustum again: the early culling queues only instances in the frustum of the
//   same view.
// - The batches that do not draw in the prepass (light goes through them, or they blend) go to the late culling
//   untested, and the late culling tests them against this frame's depth pyramid. Their draws are in the late list
//   alone, and the renderer draws them from it after the prepass. Bevy culls such phases in one pass.
// - The views of the lights are culled in one pass, with one row of groups for each view, against the frustum only,
//   as Bevy does for its shadow views without occlusion culling. A caster view keeps the instances that cast shadows,
//   and an auxiliary view keeps the batches of the prepass (IsInPrepass).
// - A view without the last frame's depth pyramid (its first frame, or one after a cut) has a pyramid id of 0, and
//   its early culling occludes nothing, as Bevy's pass without OCCLUSION_CULLING.
// - Bevy's visibility ranges are replaced by the levels of detail of a level of detail gem (MeshLods in C#), at the
//   same place in the culling. The level is picked as meshoptimizer's README picks one (Simplification, "lod_ok").
//   An instance whose mesh has a proxy draws as its proxy once its bounding sphere is fewer pixels across than the
//   texels of a view of the proxy's atlas, so a texel of the atlas covers no more than one pixel: in a map of a
//   light, fewer texels of the map. The culling counts it into its batch's proxy key, after the keys of all the draw
//   groups, and BuildIndirectParameters writes one draw of a proxy quad for each batch that kept one, with the
//   batch's proxy instances. A proxy gem gives the proxies and their shaders, for the batches of the prepass:
//   an instance of another batch draws its mesh. The auxiliary views draw the meshes.
// - There are no skins, morph targets, lightmaps or tags, and no previous_input_index: the instance holds its last
//   frame's transform.
module "DeferredRendering/Culling/Cull";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Shading.Mesh;
import Magic.View.View;
import Magic.World.World;
import DeferredRendering.Culling.MeshLods;
import DeferredRendering.Culling.OcclusionCulling;
import DeferredRendering.Culling.CullView;
import DeferredRendering.Culling.ReceiverMask;

// The indirect arguments of one indexed draw, as vkCmdDrawIndexedIndirectCount reads them.
public struct IndirectParametersIndexed
{
    public uint index_count;
    public uint instance_count;
    public uint first_index;
    public int base_vertex;
    public uint first_instance;
}

// The indirect arguments of one draw without indices, as vkCmdDrawIndirectCount reads them: Bevy's
// IndirectParametersNonIndexed.
public struct IndirectParametersNonIndexed
{
    public uint vertex_count;
    public uint instance_count;
    public uint base_vertex;
    public uint first_instance;
}

// The vertices of the quad that a proxy draws as: two triangles.
static const uint PROXY_VERTEX_COUNT = 6u;

// How much coarser a porous caster is in a shadow view than on screen: a factor on the texels or pixels that its level
// and its proxy switch follow. The idea is Unreal Engine's r.Shadow.FarShadowStaticMeshLODBias, a bias of the level of
// detail of a shadow caster; the value 4 is Magic's own (the levels are powers of 2 in metres, so 4 is 2 levels), and
// it is tuned by eye: the shadow of a crown is softened by its filter and seen only as an outline, and a caster 2
// levels coarser draws the same shadow. A solid
// caster, such as the terrain, receives its own shadow: a coarser level lies above the surface in each hollow and
// shadows it, so a solid caster takes no bias.
static const float SHADOW_LOD_BIAS = 4.0;

// The twin of CullViewMode in CasterViews.cs: how the casters of a light view pick what they draw.
enum CullViewMode : uint
{
    // The levels follow the view's texels.
    Pick = 0,
    // Each caster draws as its finest mesh.
    Finest = 1,
}

// The twin of GpuFrustum in Core's GpuFrustum.cs: the planes of the frustum of a view of a light.
public struct GpuFrustum
{
    public float4 planes[6];
}

// The twin of CullConstants in CullConstants.cs, at the heap id of the pass header's x. The header's y is the depth
// pyramid that the pass tests against.
public struct CullConstants
{
    // The view's GpuView row.
    public uint view;
    public ArrayRef<GpuInstance> instances;
    public ArrayRef<GpuMesh> meshes;
    public ArrayRef<GpuBatch> batches;
    // The levels of detail of each mesh; 0 without a level of detail gem.
    public ArrayRef<GpuMeshLod> lods;
    public ArrayRef<IndirectParametersIndexed> arguments;
    // One count of draws for each batch of each list: its keys.
    public BufferRef counts;
    // The mesh and the level of detail of each draw.
    public ArrayRef<GpuDraw> draws;
    // The kept instances of each key of each list, which the culling counts: key_count keys a list, the keys of the
    // draw groups and then one proxy key for each batch.
    public BufferRef key_counts;
    // The first slot of each key of each list, in the list's part of the slots.
    public ArrayRef<uint> key_bases;
    // For each instance of each list, for each of its one or two draws: its key, or NOT_KEPT, and its place among the
    // key's instances with its fade in the high bits (keep_instance).
    public ArrayRef<uint4> kept;
    // For each list, two slots for each instance (get_list_slots): the index of each kept instance, by key, with the
    // fade of its draw in the high bits.
    public ArrayRef<uint> slots;
    // The count of late work items, then each item: the index of an instance.
    public BufferRef late_preprocess_work_items;
    // The groups of the late culling's indirect dispatch: x is ceil(work item count / 64), y and z are 1.
    public BufferRef late_preprocess_work_item_indirect_parameters;
    public ArrayRef<GpuFrustum> light_views;
    // The metres across a texel of each light view's map, for an orthographic view of the sun; 0 for a view whose
    // instances take the camera's levels of detail.
    public ArrayRef<float> light_texels;
    // How the casters of each light view pick what they draw: a CullViewMode.
    public ArrayRef<uint> light_modes;
    public uint instance_count;
    public uint draw_count;
    public uint batch_count;
    public uint shadow_view_count;
    public uint depth_pyramid_levels;
    // The most pixels on screen that a level of detail may be off from the mesh by.
    public float detail_tolerance;
    // The draw of each batch's proxies in each list, by list and then batch.
    public ArrayRef<IndirectParametersNonIndexed> proxy_arguments;
    // One count of proxy draws for each batch of each list: 0 or 1.
    public BufferRef proxy_counts;
    // The texels across a view of each mesh's proxy, 0 for a mesh with none (MeshProxies.Texels); 0 without a gem
    // that makes proxies.
    public ArrayRef<float> proxy_texels;
    // The GPU views that were written in this frame: their frustums, texel sizes and least radii
    // replace those of the first gpu_view_count light views.
    public ArrayRef<GpuCullView> gpu_views;
    public uint gpu_view_count;
    // The receiver mask of each shadow view (Culling/ReceiverMask.slang); 0 to keep every caster in a view.
    public ArrayRef<uint> receiver_masks;
    // The world to clip matrix of each shadow view, which the receiver mask was made with.
    public ArrayRef<float4x4> light_clip_from_world;
    // How many of the first shadow views have a receiver mask. A view after them keeps each caster in its frustum,
    // as a map that is kept across frames needs.
    public uint masked_view_count;
    // The pixels of the picture for each pixel that the camera's view draws, along one axis: under 1 when an upscaling
    // gem makes the picture larger than the view. The levels of detail and the proxy switch follow the pixels of
    // the picture, so they are the same at each draw size.
    public float picture_pixel_scale;
}

// The keys of a list: one for each draw, then one proxy key for each batch.
uint get_key_count(CullConstants constants) { return constants.draw_count + constants.batch_count; }

// The slots of a list: two for each instance, as an instance that crosses a switch draws two times. So a batch's slots
// in a list start at two times its GpuBatch.first_slot.
uint get_list_slots(CullConstants constants) { return 2u * constants.instance_count; }

// The key of an instance that a list does not keep.
static const uint NOT_KEPT = 0xFFFFFFFFu;

// The lists of draws, as DrawLists in C#.
static const uint EARLY_LIST = 0u;
static const uint LATE_LIST = 1u;
static const uint FIRST_LIGHT_LIST = 2u;

// What an instance draws: its level of detail, or its proxy beyond its proxy distance.
struct InstanceIndices
{
    uint level;
    bool isProxy;
}

// What an instance draws in a view: one pick, or two while it crosses a switch. Over a band past each switch, the
// instance draws its finer and its coarser pick, and the coarser takes coarse_share of the pixels (IsFadedOut in
// Shading/Mesh.slang), so the switch is a cross-fade and not a jump. Out of a band, coarse_share is 0 and only fine
// draws.
struct InstancePick
{
    InstanceIndices fine;
    InstanceIndices coarse;
    float coarse_share;
}

// How far past a switch its cross-fade goes: the pixels across an instance at the end of the band over those at the
// switch, for a level of detail and for a proxy. 1.3 is Magic's own value, with no source: it is a band wide enough to
// hide the switch of a level at 30% more pixels, and narrow enough that the two levels draw together over few frames.
static const float FADE_RATIO = 1.3;

// The share of the coarser pick at ratio, how far past its switch an instance is: 0 at the switch, 1 at the end of the
// band.
float get_coarse_share(float ratio)
{
    return saturate((ratio - 1.0) / (FADE_RATIO - 1.0));
}

// Returns true if the frustum intersects an oriented bounding box (OBB). `aabb_center.w` should be 1.0.
// Bevy's GPU culling of a camera tests the first 5 planes, as its far plane is at infinity. The views of the lights
// test all 6, as Bevy's check_light_mesh_visibility calls Frustum::intersects_obb with intersect_far: a point or spot
// light's view ends at its range.
bool view_frustum_intersects_obb(
    float4 frustum[6], float4x3 world_from_local, float4 aabb_center, float3 aabb_half_extents, int plane_count)
{
    // Unrolled, so each index into the planes, which the shader holds by value, is a constant.
    [unroll]
    for (int i = 0; i < 6; i += 1)
    {
        if (i >= plane_count)
            break;

        // Calculate relative radius of the sphere associated with this plane.
        float4 plane_normal = frustum[i];
        float relative_radius = dot(
            abs(float3(
                dot(plane_normal.xyz, world_from_local[0]),
                dot(plane_normal.xyz, world_from_local[1]),
                dot(plane_normal.xyz, world_from_local[2]))),
            aabb_half_extents);

        // Bevy's sphere_intersects_plane_half_space.
        if (!(dot(plane_normal, aabb_center) + relative_radius > 0.0))
            return false;
    }

    return true;
}

// Whether a batch draws in the prepass: it is opaque or masked. Its instances occlude there, the two phases cull
// them against the depth pyramid, and the auxiliary views keep them.
bool IsInPrepass(GpuBatch batch)
{
    BatchPhase phase = (BatchPhase)batch.phase;
    return phase == BatchPhase.Opaque || phase == BatchPhase.Masked;
}

// The largest scale of the instance along its three axes.
float GetMaxScale(GpuInstance instance)
{
    float4x3 world_from_local = instance.world_from_local;
    return max(max(length(world_from_local[0]), length(world_from_local[1])), length(world_from_local[2]));
}

// Whether the instance can be seen in the frustum: Bevy's OBB-based frustum cull.
bool IsInFrustum(float4 frustum[6], GpuInstance instance, GpuMesh mesh, int plane_count = 5)
{
    float4 model_center = float4(mul(float4(mesh.aabb_center, 1.0), instance.world_from_local), 1.0);
    return view_frustum_intersects_obb(
        frustum, instance.world_from_local, model_center, mesh.aabb_half_extents, plane_count);
}

// Occlusion cull: the screen-space axis-aligned bounding box (AABB) of the mesh, tested against the appropriate level
// of the depth pyramid (a.k.a. hierarchical Z-buffer). If no part of the AABB is in front of the corresponding pixel
// quad in the hierarchical Z-buffer, then this mesh must be occluded. The early phase tests against the last frame's
// depth pyramid, so it uses the last frame's transform and view.
bool IsOccluded(
    GpuView view, GpuInstance instance, GpuMesh mesh, TextureRef depth_pyramid, uint depth_pyramid_levels,
    bool is_early_phase)
{
    // Initialize the AABB and the least view-space depth.
    float infinity = asfloat(0x7f800000u);
    float4 aabb = float4(infinity, infinity, -infinity, -infinity);
    float min_depth_view = infinity;

    // Build up the AABB by taking each corner of this mesh's OBB, transforming it, and updating the AABB and depth
    // accordingly.
    for (uint i = 0u; i < 8u; i += 1u)
    {
        float3 local_pos = mesh.aabb_center
            + select(bool3((i & 1u) != 0u, (i & 2u) != 0u, (i & 4u) != 0u), float3(1.0), float3(-1.0))
                * mesh.aabb_half_extents;

        float3 view_pos;
        float3 ndc_pos;
        if (is_early_phase)
        {
            float3 prev_world_pos = mul(float4(local_pos, 1.0), instance.previous_world_from_local);
            view_pos = view.position_world_to_prev_view(prev_world_pos);
            ndc_pos = view.position_world_to_prev_ndc(prev_world_pos);
        }
        else
        {
            float3 world_pos = mul(float4(local_pos, 1.0), instance.world_from_local);
            view_pos = view.position_world_to_view(world_pos);
            ndc_pos = view.position_world_to_ndc(world_pos);
        }

        float2 uv_pos = ndc_to_uv(ndc_pos.xy);

        // Update the AABB and the least view-space depth.
        aabb = float4(min(aabb.xy, uv_pos), max(aabb.zw, uv_pos));
        min_depth_view = min(min_depth_view, view_pos.z);
    }

    // Clip to the near plane to avoid the NDC depth becoming greater than 1.
    float near = is_early_phase ? view.prev_clip_from_view[3][2] : view.clip_from_view[3][2];
    min_depth_view = max(near, min_depth_view);

    // Figure out the depth of the occluder, and compare it to our own depth.
    float2 aabb_pixel_size = get_aabb_size_in_pixels(aabb, depth_pyramid);
    float occluder_depth_ndc = get_occluder_depth(aabb, aabb_pixel_size, depth_pyramid, depth_pyramid_levels);
    float max_depth_ndc = near / min_depth_view;

    return max_depth_ndc < occluder_depth_ndc;
}

// The pixels of the disc of an instance's bounding sphere that each triangle of a level must have at least. The disc
// holds about 3 times the pixels that a tree covers, and about half of a mesh's triangles face away or are hidden, so
// 8 is about 2 pixels for each triangle that shows. The value is Magic's own, with no source.
static const float MIN_DISC_PIXELS_PER_TRIANGLE = 8.0;

// The most indices that a level of an instance may have in a view whose pixels are pixel_metres across at the
// instance: a finer level has triangles smaller than the pixels can show (Nanite aims at about one triangle for each
// pixel). A level's error does not say this for foliage: its leaves are many small parts, and a level with half of
// their triangles is far off from the mesh, so its error allows it only when the tree is as small as its proxy.
float GetMaxIndices(float bounding_radius, float scale, float pixel_metres)
{
    float radius = bounding_radius * scale / max(pixel_metres, 1e-9);
    return 3.0 * Pi * radius * radius / MIN_DISC_PIXELS_PER_TRIANGLE;
}

// Whether an instance can draw as its proxy: its mesh has one, and its batch has a proxy draw. The proxy of a mesh is
// baked with the material of an opaque or masked batch, and only such a batch has a proxy draw. So an instance of
// another batch, which shares the mesh, draws the mesh.
bool HasProxy(CullConstants constants, GpuInstance instance)
{
    return constants.proxy_texels.id != 0u && constants.proxy_texels[instance.mesh] > 0.0
        && IsInPrepass(constants.batches[instance.batch]);
}

// The metres across a pixel of a camera's view at the near side of an instance's bounding sphere: one pixel at the
// depth d along the view's axis is d * tan(fov / 2) * 2 / height in the world, as the projection divides by the depth,
// not by the distance. The levels of detail and the proxy switch follow the pixels of the picture. So a move to the
// side or up does not switch them, and each switch lies on a plane parallel to the picture.
float GetPixelMetres(GpuView view, CullConstants constants, GpuInstance instance, GpuMesh mesh)
{
    float3 center = mul(float4(mesh.aabb_center, 1.0), instance.world_from_local);
    float d = max(0.0, view.position_world_to_view(center).z - mesh.bounding_radius * GetMaxScale(instance));
    // clip_from_view[1][1] is 1 / tan(fov / 2).
    return d * (2.0 / (view.clip_from_view[1][1] * view.viewport.w)) * constants.picture_pixel_scale;
}

// What an instance draws into a view whose pixels are pixel_metres across where it is. With levels of detail, it is
// the coarsest level whose error is under the pixel error of pixels at least level_metres across, as meshoptimizer's
// README picks a level: the error in the world is the level's error times the instance's largest scale. With
// can_use_proxy, an instance whose bounding sphere covers fewer pixels than the texels of a view of its proxy's atlas
// draws as its proxy: a texel of the atlas then covers no more than one pixel. A view of the atlas spans the bounding
// sphere, as the bake of the proxy draws it. An instance with a proxy takes no level that only the count of its
// triangles allows (GetMaxIndices): such a level of foliage has pruned its leaves, and the switch to it changed the
// whole crown. Its proxy stands in for those levels. With is_fading, the instance crosses each switch over a band
// (InstancePick).
InstancePick GetInstancePick(
    CullConstants constants,
    GpuInstance instance,
    GpuMesh mesh,
    float pixel_metres,
    float level_metres,
    bool can_use_proxy,
    bool is_fading)
{
    InstanceIndices finest = { 0u, false };
    InstancePick pick = { finest, finest, 0.0 };
    float scale = GetMaxScale(instance);
    bool has_proxy = can_use_proxy && HasProxy(constants, instance);
    if (has_proxy)
    {
        // How far past the proxy switch the instance is: the proxy's texels over the pixels across the bounding sphere.
        float ratio = constants.proxy_texels[instance.mesh] * pixel_metres
            / max(2.0 * mesh.bounding_radius * scale, 1e-9);
        float share = is_fading ? get_coarse_share(ratio) : (ratio > 1.0 ? 1.0 : 0.0);
        InstanceIndices proxy = { 0u, true };
        if (share >= 1.0)
        {
            pick.fine = proxy;
            return pick;
        }

        pick.coarse = proxy;
        pick.coarse_share = share;
    }

    if (constants.lods.id == 0u)
        return pick;

    uint level_count = LoadLodCount(constants.lods, instance.mesh);
    // A mesh with no levels, or whose levels are not on the GPU yet, draws itself: the loop below needs one level.
    if (level_count == 0u)
        return pick;

    level_metres = max(level_metres, pixel_metres);
    float max_indices = level_metres > 0.0 && !has_proxy
        ? GetMaxIndices(mesh.bounding_radius, scale, level_metres)
        : 1e30;
    for (uint level = level_count - 1u; level > 0u; level--)
    {
        // How far past this level's switch the instance is: by the level's error, or by the triangles of the level
        // before it.
        float error = LoadLod(constants.lods, instance.mesh, level).error * scale;
        float finer_indices = float(LoadLod(constants.lods, instance.mesh, level - 1u).index_count);
        float ratio = max(level_metres * constants.detail_tolerance / max(error, 1e-12), finer_indices / max_indices);
        if (ratio < 1.0)
            continue;

        pick.fine.level = level;
        // An instance that crosses its proxy switch does not cross a level too.
        float share = get_coarse_share(ratio);
        if (is_fading && pick.coarse_share == 0.0 && share < 1.0)
        {
            pick.coarse = pick.fine;
            pick.fine.level = level - 1u;
            pick.coarse_share = share;
        }

        return pick;
    }

    return pick;
}

// What an instance draws in a camera's view, at the levels of pixels at least level_metres across (GetInstancePick).
InstancePick GetCameraPick(
    GpuView view,
    CullConstants constants,
    GpuInstance instance,
    GpuMesh mesh,
    float level_metres,
    bool can_use_proxy,
    bool is_fading)
{
    return GetInstancePick(
        constants, instance, mesh, GetPixelMetres(view, constants, instance, mesh), level_metres, can_use_proxy,
        is_fading);
}

// Counts one draw of an instance into its key: a proxy's key is its batch's proxy key. Returns the key, and the place
// there with the draw's fade in the high bits (EncodeFade in Shading/Mesh.slang).
uint2 count_into_key(CullConstants constants, uint list, GpuInstance instance, InstanceIndices indices, uint fade)
{
    uint key = indices.isProxy ? constants.draw_count + instance.batch : instance.first_draw + indices.level;
    uint place = constants.key_counts.InterlockedAdd((list * get_key_count(constants) + key) * 4u, 1u);
    return uint2(key, place | fade);
}

// Keeps an instance in a list: counts each draw of its pick into its key, and notes the keys and the places there for
// ScatterInstances.
void keep_instance(CullConstants constants, uint list, uint instance_index, GpuInstance instance, InstancePick pick)
{
    uint4 kept = uint4(NOT_KEPT, 0u, NOT_KEPT, 0u);
    if (pick.coarse_share > 0.0)
    {
        kept.xy = count_into_key(constants, list, instance, pick.fine, EncodeFade(false, pick.coarse_share));
        kept.zw = count_into_key(constants, list, instance, pick.coarse, EncodeFade(true, pick.coarse_share));
    }
    else
    {
        kept.xy = count_into_key(constants, list, instance, pick.fine, 0u);
    }

    constants.kept[list * constants.instance_count + instance_index] = kept;
}

// Whether the list is that of a GPU view that keeps no instance in this frame (GpuCullView.is_skipped). Its culling,
// its draws and its slots do no work, and its batches have no draw.
bool IsSkippedList(CullConstants constants, uint list)
{
    if (list < FIRST_LIGHT_LIST || list - FIRST_LIGHT_LIST >= constants.gpu_view_count)
        return false;

    return constants.gpu_views[list - FIRST_LIGHT_LIST].is_skipped != 0u;
}

// Notes that a list does not keep an instance.
void drop_instance(CullConstants constants, uint list, uint instance_index)
{
    constants.kept[list * constants.instance_count + instance_index] = uint4(NOT_KEPT, 0u, NOT_KEPT, 0u);
}

// The early culling of the main view: each instance in the frustum that the last frame's depth pyramid does not
// occlude draws in the early prepass. The others, and those of the batches that do not draw in the prepass, are
// queued for the late culling.
[shader("compute")]
[numthreads(64, 1, 1)]
public void CullInstancesEarly(uint3 global_invocation_id : SV_DispatchThreadID)
{
    CullConstants constants = LoadConstants<CullConstants>();
    uint instance_index = global_invocation_id.x;
    if (instance_index >= constants.instance_count)
        return;

    GpuView view = LoadConstants<GpuView>(constants.view);
    GpuInstance instance = constants.instances[instance_index];
    GpuMesh mesh = constants.meshes[instance.mesh];
    drop_instance(constants, LATE_LIST, instance_index);
    if (!IsInFrustum(view.frustum, instance, mesh))
    {
        drop_instance(constants, EARLY_LIST, instance_index);
        return;
    }

    TextureRef depth_pyramid = { GetPassHeader().y };
    bool is_prepass = IsInPrepass(constants.batches[instance.batch]);
    if (is_prepass
        && (depth_pyramid.id == 0u
            || !IsOccluded(view, instance, mesh, depth_pyramid, constants.depth_pyramid_levels, true)))
    {
        InstancePick pick = GetCameraPick(view, constants, instance, mesh, 0.0, true, true);
        keep_instance(constants, EARLY_LIST, instance_index, instance, pick);
        return;
    }

    drop_instance(constants, EARLY_LIST, instance_index);

    // Make a note of this mesh so that we examine it again in the late phase, so that we handle the case in which a
    // mesh that was invisible last frame became visible in this frame.
    uint output_work_item_index = constants.late_preprocess_work_items.InterlockedAdd(0u, 1u);
    if (output_work_item_index % 64u == 0u)
    {
        // Our workgroup size is 64, and the indirect parameters for the late mesh preprocessing phase are counted in
        // workgroups, so if we're the first thread in this workgroup, bump the workgroup count.
        constants.late_preprocess_work_item_indirect_parameters.InterlockedAdd(0u, 1u);
    }

    // Enqueue a work item for the late prepass phase.
    constants.late_preprocess_work_items.Store<uint>((output_work_item_index + 1u) * 4u, instance_index);
}

// The late culling of the main view: each queued instance that this frame's depth pyramid does not occlude draws in
// the late list. The late prepass draws those of the prepass batches, and the renderer's transparency the others.
[shader("compute")]
[numthreads(64, 1, 1)]
public void CullInstancesLate(uint3 global_invocation_id : SV_DispatchThreadID)
{
    CullConstants constants = LoadConstants<CullConstants>();
    uint work_item_index = global_invocation_id.x;
    if (work_item_index >= constants.late_preprocess_work_items.Load<uint>(0u))
        return;

    uint instance_index = constants.late_preprocess_work_items.Load<uint>((work_item_index + 1u) * 4u);
    GpuView view = LoadConstants<GpuView>(constants.view);
    GpuInstance instance = constants.instances[instance_index];
    GpuMesh mesh = constants.meshes[instance.mesh];
    TextureRef depth_pyramid = { GetPassHeader().y };
    if (IsOccluded(view, instance, mesh, depth_pyramid, constants.depth_pyramid_levels, false))
        return;

    // A batch that blends or lets light through draws all its pixels, so only the prepass batches cross-fade.
    bool is_fading = IsInPrepass(constants.batches[instance.batch]);
    InstancePick pick = GetCameraPick(view, constants, instance, mesh, 0.0, true, is_fading);
    keep_instance(constants, LATE_LIST, instance_index, instance, pick);
}

// Bittner et al.'s shadow caster culling (Culling/ReceiverMask.slang): whether the light-space bounding rectangle of
// the instance's box covers a texel of the shadow view's receiver mask, so that its shadow can fall on a surface that
// the camera sees. A box with a corner behind a perspective light view keeps the instance, as its rectangle is not
// bounded.
bool HasVisibleReceiver(CullConstants constants, uint light_view, GpuInstance instance, GpuMesh mesh)
{
    float4x4 clip_from_world = get_light_clip_from_world(
        constants.light_clip_from_world, constants.gpu_views, constants.gpu_view_count, light_view);
    float2 uv_min = float2(1e30);
    float2 uv_max = float2(-1e30);
    for (uint i = 0u; i < 8u; i += 1u)
    {
        float3 local_pos = mesh.aabb_center
            + select(bool3((i & 1u) != 0u, (i & 2u) != 0u, (i & 4u) != 0u), float3(1.0), float3(-1.0))
                * mesh.aabb_half_extents;
        float4 clip = mul(float4(mul(float4(local_pos, 1.0), instance.world_from_local), 1.0), clip_from_world);
        if (clip.w <= 0.0)
            return true;

        float2 uv = ndc_to_uv(clip.xy / clip.w);
        uv_min = min(uv_min, uv);
        uv_max = max(uv_max, uv);
    }

    return has_receivers(constants.receiver_masks, light_view, uv_min, uv_max);
}

// The culling of the views of the lights, by their frustums alone: the caster views first, then the auxiliary
// views. Group row y is light view y.
[shader("compute")]
[numthreads(64, 1, 1)]
public void CullLightViews(uint3 global_invocation_id : SV_DispatchThreadID)
{
    CullConstants constants = LoadConstants<CullConstants>();
    uint instance_index = global_invocation_id.x;
    if (instance_index >= constants.instance_count)
        return;

    uint light_view = global_invocation_id.y;
    uint list = FIRST_LIGHT_LIST + light_view;
    if (IsSkippedList(constants, list))
        return;

    GpuInstance instance = constants.instances[instance_index];
    bool is_kept = light_view < constants.shadow_view_count
        ? (instance.flags & MESH_FLAGS_SHADOW_CASTER_BIT) != 0u
        : IsInPrepass(constants.batches[instance.batch]);
    if (!is_kept)
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    GpuMesh mesh = constants.meshes[instance.mesh];
    float4 planes[6] = constants.light_views[light_view].planes;
    float texel = constants.light_texels[light_view];
    // Each caster casts in the view of a point or spot light. A GPU view takes its own least radius, as Unreal
    // Engine's r.Shadow.RadiusThreshold.
    float min_radius = 0.0;
    if (light_view < constants.gpu_view_count)
    {
        GpuCullView gpu_view = constants.gpu_views[light_view];
        planes = gpu_view.planes;
        texel = gpu_view.texel_size;
        min_radius = gpu_view.min_radius;
    }

    float radius = mesh.bounding_radius * GetMaxScale(instance);
    if (radius < min_radius || !IsInFrustum(planes, instance, mesh, 6))
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    // A shadow view keeps only the casters whose shadow can fall on a surface that the camera sees.
    bool is_masked = light_view < constants.masked_view_count && constants.receiver_masks.id != 0u;
    if (is_masked && !HasVisibleReceiver(constants, light_view, instance, mesh))
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    // The levels of detail of a view of a light follow its texels, as meshoptimizer's README picks a level by the pixel
    // of the view that it draws into, SHADOW_LOD_BIAS times coarser for a porous caster. A view of the sun that follows
    // the camera draws each caster never finer than the camera does, and switches it to its proxy where the camera
    // does, as a proxy's shadow on the mesh differs from the mesh's own. It cross-fades each switch, so a switch fades
    // in the shadow too. A map that is kept across frames outlasts the camera's place: its texels set its proxies too,
    // and it switches at once. A view of a point or spot light has the mode CullViewMode.Finest, so it draws each
    // caster at its finest level and never as a proxy: its map is kept across frames too. An auxiliary view has no
    // proxies: each of its instances takes the camera's level, or a coarser one by its texels.
    GpuView view = LoadConstants<GpuView>(constants.view);
    float level_metres = (instance.flags & MESH_FLAGS_POROUS_BIT) != 0u ? texel * SHADOW_LOD_BIAS : texel;
    InstancePick pick;
    if (light_view >= constants.shadow_view_count)
        pick = GetCameraPick(view, constants, instance, mesh, texel, false, false);
    else if ((CullViewMode)constants.light_modes[light_view] == CullViewMode.Finest)
        pick = GetInstancePick(constants, instance, mesh, 0.0, 0.0, false, false);
    else if (light_view < constants.masked_view_count || texel == 0.0)
        pick = GetCameraPick(view, constants, instance, mesh, level_metres, true, true);
    else
        pick = GetInstancePick(constants, instance, mesh, level_metres, level_metres, true, false);

    keep_instance(constants, list, instance_index, instance, pick);
}

// The indices of one level of a mesh: the mesh's own for level 0, else the level's. A level the mesh does not have
// draws nothing, as no instance is counted into it.
uint2 GetLevelIndices(CullConstants constants, uint mesh_index, uint level)
{
    GpuMesh mesh = constants.meshes[mesh_index];
    if (level == 0u || constants.lods.id == 0u)
        return uint2(mesh.first_index, mesh.index_count);

    if (level >= LoadLodCount(constants.lods, mesh_index))
        return uint2(0u, 0u);

    GpuMeshLod lod = LoadLod(constants.lods, mesh_index, level);
    return uint2(lod.first_index, lod.index_count);
}

// The keys that a group of BuildIndirectParameters sums at a time.
static const uint BUILD_GROUP_SIZE = 256u;

// For each thread of the group, the draws and the instances of the keys of the chunk up to its own.
groupshared uint2 build_sums[BUILD_GROUP_SIZE];

// Bevy's build_indirect_params, for each batch of each list from the pass header's y on, one group of each batch
// (x) and list (y): the draw of each key that kept an instance, with the instances that the culling counted into it,
// which start at the key's first slot, each key's slots after the slots of the keys before it in the batch. The
// batch's draws are packed from its first draw in the order of its keys, and its count is how many it wrote. Then the
// batch's proxy draw, with its count of 0 or 1. The group takes the keys in chunks of BUILD_GROUP_SIZE, and the
// naive scan of GPU Gems 3, chapter 39 (Algorithm 1), gives each key the draws and the instances of the keys before
// it in its chunk.
[shader("compute")]
[numthreads(BUILD_GROUP_SIZE, 1, 1)]
public void BuildIndirectParameters(uint3 group_id : SV_GroupID, uint3 thread_id : SV_GroupThreadID)
{
    CullConstants constants = LoadConstants<CullConstants>();
    uint list = GetPassHeader().y + group_id.y;
    uint batch_index = group_id.x;
    if (batch_index >= constants.batch_count)
        return;

    // A skipped list's draw counts start at 0 each frame; its proxy counts do not.
    if (IsSkippedList(constants, list))
    {
        if (thread_id.x == 0u)
            constants.proxy_counts.Store<uint>((list * constants.batch_count + batch_index) * 4u, 0u);

        return;
    }

    GpuBatch batch = constants.batches[batch_index];
    uint key_count = get_key_count(constants);
    uint first_slot = list * get_list_slots(constants);
    uint batch_slot = 2u * batch.first_slot;
    uint thread = thread_id.x;

    // The draws and the instances of the chunks before this one.
    uint written = 0u;
    uint filled = 0u;
    for (uint start = 0u; start < batch.max_draws; start += BUILD_GROUP_SIZE)
    {
        bool isKey = start + thread < batch.max_draws;
        uint key = batch.first_draw + start + thread;
        uint at = list * key_count + key;
        uint count = isKey ? constants.key_counts.Load<uint>(at * 4u) : 0u;
        uint2 own = uint2(count > 0u ? 1u : 0u, count);

        // The inclusive sum of each thread's draws and instances, in log2(BUILD_GROUP_SIZE) steps.
        build_sums[thread] = own;
        GroupMemoryBarrierWithGroupSync();
        for (uint offset = 1u; offset < BUILD_GROUP_SIZE; offset <<= 1u)
        {
            uint2 lower = thread >= offset ? build_sums[thread - offset] : uint2(0u, 0u);
            GroupMemoryBarrierWithGroupSync();
            build_sums[thread] += lower;
            GroupMemoryBarrierWithGroupSync();
        }

        uint2 before = build_sums[thread] - own;
        uint2 chunk = build_sums[BUILD_GROUP_SIZE - 1u];
        if (isKey)
        {
            uint key_base = batch_slot + filled + before.y;
            constants.key_bases[at] = key_base;
            if (count > 0u)
            {
                GpuDraw draw = constants.draws[key];
                uint mesh_index = draw.mesh;
                uint2 indices = GetLevelIndices(constants, mesh_index, draw.level);

                IndirectParametersIndexed parameters;
                parameters.index_count = indices.y;
                parameters.instance_count = count;
                parameters.first_index = indices.x;
                parameters.base_vertex = constants.meshes[mesh_index].vertex_offset;
                parameters.first_instance = first_slot + key_base;
                constants.arguments[list * constants.draw_count + batch.first_draw + written + before.x] = parameters;
            }
        }

        written += chunk.x;
        filled += chunk.y;

        // Every thread read the chunk's sums before the next chunk writes its own.
        GroupMemoryBarrierWithGroupSync();
    }

    if (thread != 0u)
        return;

    constants.counts.Store<uint>((list * constants.batch_count + batch_index) * 4u, written);

    uint proxy_at = list * key_count + constants.draw_count + batch_index;
    uint proxy_count = constants.key_counts.Load<uint>(proxy_at * 4u);
    uint proxy_base = batch_slot + filled;
    constants.key_bases[proxy_at] = proxy_base;
    IndirectParametersNonIndexed proxies;
    proxies.vertex_count = PROXY_VERTEX_COUNT;
    proxies.instance_count = proxy_count;
    proxies.base_vertex = 0u;
    proxies.first_instance = first_slot + proxy_base;
    constants.proxy_arguments[list * constants.batch_count + batch_index] = proxies;
    constants.proxy_counts.Store<uint>((list * constants.batch_count + batch_index) * 4u, proxy_count > 0u ? 1u : 0u);
}

// Writes each instance that a list kept into its slot, for each list from the pass header's y on, group row y the
// list. The late list takes the late work items in place of every instance.
[shader("compute")]
[numthreads(64, 1, 1)]
public void ScatterInstances(uint3 global_invocation_id : SV_DispatchThreadID)
{
    CullConstants constants = LoadConstants<CullConstants>();
    uint list = GetPassHeader().y + global_invocation_id.y;
    uint instance_index = global_invocation_id.x;
    if (IsSkippedList(constants, list))
        return;

    if (list == LATE_LIST)
    {
        if (instance_index >= constants.late_preprocess_work_items.Load<uint>(0u))
            return;

        instance_index = constants.late_preprocess_work_items.Load<uint>((instance_index + 1u) * 4u);
    }
    else if (instance_index >= constants.instance_count)
    {
        return;
    }

    uint4 kept = constants.kept[list * constants.instance_count + instance_index];
    uint first_slot = list * get_list_slots(constants);
    uint first_key = list * get_key_count(constants);
    if (kept.x != NOT_KEPT)
    {
        uint place = kept.y & INSTANCE_INDEX_MASK;
        uint slot = first_slot + constants.key_bases[first_key + kept.x] + place;
        constants.slots[slot] = instance_index | (kept.y & ~INSTANCE_INDEX_MASK);
    }

    if (kept.z != NOT_KEPT)
    {
        uint place = kept.w & INSTANCE_INDEX_MASK;
        uint slot = first_slot + constants.key_bases[first_key + kept.z] + place;
        constants.slots[slot] = instance_index | (kept.w & ~INSTANCE_INDEX_MASK);
    }
}
