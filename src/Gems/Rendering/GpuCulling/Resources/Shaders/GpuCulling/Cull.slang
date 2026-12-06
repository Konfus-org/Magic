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
//   mesh draw with an instance count. Its draw is a key: the instance's draw group (its batch and its mesh, which the
//   renderer numbers) times MAX_LEVELS plus the level. The culling counts each kept instance into its key's count with
//   an atomic, as Bevy's preprocess counts into indirect_parameters_metadata, and keeps the instance's key and place.
//   Then BuildIndirectParameters, Bevy's build_indirect_params, writes the draw of each key that kept an instance,
//   its instance count and the first of its slots, and ScatterInstances writes each kept instance into its slot. As
//   Bevy's MULTI_DRAW_INDIRECT_COUNT_SUPPORTED path, a key with no instance writes no draw: the draws of a batch are
//   packed from its first draw on, and the batch's count is how many it wrote, which the indirect count draws read.
//   Bevy appends with an atomic in each batch set, in no fixed order. Here one group of each batch and list packs its
//   draws in the order of their keys, with a prefix sum over the keys (the naive scan, Algorithm 1 of GPU Gems 3,
//   chapter 39, "Parallel Prefix Sum (Scan) with CUDA", Harris, Sengupta and Owens). So two surfaces at the same depth
//   draw in the same order each frame, and the one drawn last wins the same pixels each frame. A slot holds the index
//   of an instance, which the vertex stage reads at its instance id. Bevy's slots are its per-view mesh uniforms,
//   laid out on the CPU for each bin's capacity; here each batch's slots are laid out on the CPU for its instances
//   (GpuBatch.first_slot), and a key's slots follow those of the keys before it in its batch. The early, late and
//   main metadata counts and the indexed and non-indexed split are not needed.
// - A late work item is the index of an instance alone, as the instance names its batch. Its count is the first word
//   of the work items, not a field of LatePreprocessWorkItemIndirectParameters: the late pass reads the count as a
//   storage buffer and the dispatch as an indirect buffer, and the render graph keeps one access for each buffer in a
//   pass. So that struct has no work_item_count and no pad.
// - The late culling does not test the frustum again: the early culling queues only instances in the frustum of the
//   same view.
// - The batches that do not draw in the prepass (light goes through them, or they blend) go to the late culling
//   untested, and the late culling tests them against this frame's depth pyramid. Their draws are in the late list
//   alone. Bevy culls such phases in one pass.
// - The views of the lights are culled in one pass, with one row of groups for each view, against the frustum only,
//   as Bevy does for its shadow views without occlusion culling. A shadow view keeps the instances that cast shadows,
//   and a view of the sky's occlusion keeps the batches with BATCH_FLAGS_REFLECTIVE_BIT.
// - A view without the last frame's depth pyramid (its first frame, or one after a cut) has a pyramid id of 0, and
//   its early culling occludes nothing, as Bevy's pass without OCCLUSION_CULLING.
// - Bevy's visibility ranges are replaced by the levels of detail of a level of detail gem (MeshLods in C#), at the
//   same place in the culling. The level is picked as meshoptimizer's README picks one (Simplification, "lod_ok").
//   An instance whose mesh has an impostor draws as its impostor once its bounding sphere is fewer pixels across than
//   a view of the impostor's atlas has texels, so the impostor is never magnified: in a map of a light, fewer texels
//   of the map. The culling counts it into its batch's impostor key, after the keys of all the draw groups, and
//   BuildIndirectParameters writes one draw of an impostor quad for each batch that kept one, with the batch's
//   impostor instances. An impostor gem gives the impostors and their shaders. The views from above of the
//   sky's occlusion draw the meshes.
// - There are no skins, morph targets, lightmaps or tags, and no previous_input_index: the instance holds its last
//   frame's transform.
module "GpuCulling/Cull";
import Core.Heap;
import Core.Math;
import Core.Pass;
import ForwardRendering.View;
import ForwardRendering.Scene;
import GpuCulling.OcclusionCulling;
import ForwardRendering.ImpostorRow;
import ForwardRendering.Lights;
import GpuCulling.ReceiverMask;

// The twin of GpuBatch in ForwardRendering/GpuRows.cs: where a batch's draws go in each list, and what it draws into.
public struct GpuBatch
{
    // The batch's first key and its keys: its draw groups times MAX_LEVELS.
    public uint first_draw;
    public uint max_draws;
    public uint flags;
    // The batch's first slot in each list: one slot for each of its instances follows it.
    public uint first_slot;
}

// The batch draws in the prepass: its instances occlude, and the two phases cull them against the depth pyramid.
public static const uint BATCH_FLAGS_PREPASS_BIT = 1u << 0;
public static const uint BATCH_FLAGS_SHADOW_CASTER_BIT = 1u << 1;
// The batch draws into the views of the other gems that draw the opaque surfaces, such as the sky's occlusion.
public static const uint BATCH_FLAGS_REFLECTIVE_BIT = 1u << 2;

// One level of detail of a mesh: its part of the levels' index buffer, and its error in the mesh's own metres.
public struct GpuMeshLod
{
    public uint first_index;
    public uint index_count;
    public float error;
    public uint pad;
}

// The most levels a mesh has, as MeshLods.MaxLevels in C#.
public static const uint MAX_LEVELS = 8u;

// The twin of the GpuMeshLods row that MeshLods.Levels in ForwardRendering/Records.cs holds for each mesh. Level 0 is
// the mesh itself, and each level after it is coarser.
public struct GpuMeshLods
{
    public uint level_count;
    // Not read: an impostor gem's table (CullConstants.impostors) picks the impostors.
    public float impostor_distance;
    public uint pad0;
    public uint pad1;
    public GpuMeshLod levels[MAX_LEVELS];
}

// The functions below read one field of a mesh's row from the table itself. A copy of the row, indexed by a level that
// is known only as the shader runs, makes the compiler keep all its levels in memory for each thread (Shader Standards).

// How many levels a mesh has; 0 while they are not on the GPU.
uint LoadLodCount(ArrayRef<GpuMeshLods> lods, uint mesh)
{
    BufferRef buffer = { lods.id };
    return buffer.Load<uint>(mesh * sizeof(GpuMeshLods));
}

// One level of a mesh. The levels follow the row's four words.
GpuMeshLod LoadLod(ArrayRef<GpuMeshLods> lods, uint mesh, uint level)
{
    BufferRef buffer = { lods.id };
    return buffer.Load<GpuMeshLod>(mesh * sizeof(GpuMeshLods) + 16u + level * sizeof(GpuMeshLod));
}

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

// The vertices of the quad that an impostor draws as: two triangles.
static const uint IMPOSTOR_VERTEX_COUNT = 6u;

// How much coarser a caster is in a shadow view than on screen: a factor on the texels or pixels that its level and
// its impostor switch follow, as Unreal Engine's r.Shadow.FarShadowStaticMeshLODBias. A shadow is softened by its
// filter and seen only as an outline, so a caster 2 levels coarser draws the same shadow.
static const float SHADOW_LOD_BIAS = 4.0;

// The least radius in metres of a caster's bounding sphere that casts in the view of a point or spot light: each
// caster casts. A fitted cascade of the sun takes its own, as Unreal Engine's r.Shadow.RadiusThreshold.
static const float LIGHT_VIEW_MIN_CASTER_RADIUS = 0.0;

// The parameters for the indirect compute dispatch for the late mesh preprocessing phase.
public struct LatePreprocessWorkItemIndirectParameters
{
    // The number of workgroups we're going to dispatch: always ceil(work_item_count / 64).
    public uint dispatch_x;
    // The number of workgroups in the Y direction; always 1.
    public uint dispatch_y;
    // The number of workgroups in the Z direction; always 1.
    public uint dispatch_z;
}

// The planes of the frustum of a view of a light, as FrustumPlanes in C#.
public struct GpuFrustum
{
    public float4 planes[6];
}

// The twin of CullConstants in Renderer.cs, at the heap id of the pass header's x. The header's y is the depth
// pyramid that the pass tests against.
public struct CullConstants
{
    // The view's GpuView row.
    public uint view;
    public ArrayRef<GpuInstance> instances;
    public ArrayRef<GpuMesh> meshes;
    public ArrayRef<GpuBatch> batches;
    // The levels of detail of each mesh; 0 without a level of detail gem.
    public ArrayRef<GpuMeshLods> lods;
    public ArrayRef<IndirectParametersIndexed> arguments;
    // One count of draws for each batch of each list: its keys.
    public BufferRef counts;
    // The mesh of each draw group.
    public ArrayRef<uint> group_meshes;
    // The kept instances of each key of each list, which the culling counts: key_count keys a list, the keys of the
    // draw groups and then one impostor key for each batch.
    public BufferRef key_counts;
    // The first slot of each key of each list, in the list's part of the slots.
    public ArrayRef<uint> key_bases;
    // For each instance of each list: its key, or NOT_KEPT, and its place among the key's instances.
    public ArrayRef<uint2> kept;
    // For each list, as many slots as instances: the index of each kept instance, by key.
    public ArrayRef<uint> slots;
    // The count of late work items, then each item: the index of an instance.
    public BufferRef late_preprocess_work_items;
    public BufferRef late_preprocess_work_item_indirect_parameters;
    public ArrayRef<GpuFrustum> light_views;
    // The metres across a texel of each light view's map, for an orthographic view of the sun; 0 for a view whose
    // instances take the camera's levels of detail.
    public ArrayRef<float> light_texels;
    public uint instance_count;
    public uint draw_count;
    public uint batch_count;
    public uint shadow_view_count;
    public uint depth_pyramid_levels;
    // The most pixels on screen that a level of detail may be off from the mesh by.
    public float lod_pixel_error;
    public uint list_count;
    public uint light_view_count;
    // The draw of each batch's impostors in each list, by list and then batch.
    public ArrayRef<IndirectParametersNonIndexed> impostor_arguments;
    // One count of impostor draws for each batch of each list: 0 or 1.
    public BufferRef impostor_counts;
    // The impostor of each mesh; 0 without an impostor gem.
    public ArrayRef<GpuImpostor> impostors;
    // The sun's cascades that the shadow gem fitted on the GPU in this frame: their frustums, texel sizes and least
    // caster radii replace those of the first fitted_cascade_count light views.
    public ArrayRef<FittedCascade> fitted_cascades;
    public uint fitted_cascade_count;
    // The receiver mask of each shadow view (GpuCulling/ReceiverMask.slang); 0 to keep every caster in a view.
    public ArrayRef<uint> receiver_masks;
    // The world to clip matrix of each shadow view, which the receiver mask was made with.
    public ArrayRef<float4x4> light_clip_from_world;
    // How much an impostor may be magnified before its mesh draws itself: the impostor switch takes this many times the
    // texels of its atlas's view. At least 1.
    public float impostor_magnification;
    // How many of the first shadow views have a receiver mask. A view after them keeps each caster in its frustum,
    // as a map that is kept across frames needs.
    public uint masked_view_count;
    // The pixels of the picture for each pixel that the camera's view draws, along one axis: under 1 when an upscaling
    // gem makes the picture larger than the view. The levels of detail and the impostor switch follow the pixels of
    // the picture, so they are the same at each draw size.
    public float picture_pixel_scale;
}

// The keys of a list: one for each draw, then one impostor key for each batch.
uint get_key_count(CullConstants constants) { return constants.draw_count + constants.batch_count; }

// The key of an instance that a list does not keep.
static const uint NOT_KEPT = 0xFFFFFFFFu;

// The lists of draws, as DrawLists in C#.
static const uint EARLY_LIST = 0u;
static const uint LATE_LIST = 1u;
static const uint FIRST_LIGHT_LIST = 2u;

// The part of the indices that an instance draws: its level of detail, or its impostor beyond its impostor distance.
struct InstanceIndices
{
    uint first_index;
    uint index_count;
    uint level;
    bool isDrawn;
    bool isImpostor;
}

// Returns true if the frustum intersects an oriented bounding box (OBB). `aabb_center.w` should be 1.0.
// Bevy's GPU culling of a camera tests the first 5 planes, as its far plane is at infinity. The views of the lights
// test all 6, as Bevy's check_light_mesh_visibility calls Frustum::intersects_obb with intersect_far: a point or spot
// light's view ends at its range.
bool view_frustum_intersects_obb(float4 frustum[6], float4x3 world_from_local, float4 aabb_center, float3 aabb_half_extents, int plane_count)
{
    for (int i = 0; i < plane_count; i += 1)
    {
        // Calculate relative radius of the sphere associated with this plane.
        float4 plane_normal = frustum[i];
        float relative_radius = dot(
            abs(float3(
                dot(plane_normal.xyz, world_from_local[0]),
                dot(plane_normal.xyz, world_from_local[1]),
                dot(plane_normal.xyz, world_from_local[2]))),
            aabb_half_extents);

        // Check the frustum plane.
        if (!sphere_intersects_plane_half_space(plane_normal, aabb_center, relative_radius))
            return false;
    }

    return true;
}

bool sphere_intersects_plane_half_space(float4 plane, float4 sphere_center, float sphere_radius)
{
    return dot(plane, sphere_center) + sphere_radius > 0.0;
}

// Whether the instance can be seen in the frustum: Bevy's OBB-based frustum cull.
bool IsInFrustum(float4 frustum[6], GpuInstance instance, GpuMesh mesh, int plane_count = 5)
{
    if ((instance.flags & MESH_FLAGS_NO_FRUSTUM_CULLING_BIT) != 0u)
        return true;

    float4 model_center = float4(mul(float4(mesh.aabb_center, 1.0), instance.world_from_local), 1.0);
    return view_frustum_intersects_obb(frustum, instance.world_from_local, model_center, mesh.aabb_half_extents, plane_count);
}

// Occlusion cull: the screen-space axis-aligned bounding box (AABB) of the mesh, tested against the appropriate level
// of the depth pyramid (a.k.a. hierarchical Z-buffer). If no part of the AABB is in front of the corresponding pixel
// quad in the hierarchical Z-buffer, then this mesh must be occluded. The early phase tests against the last frame's
// depth pyramid, so it uses the last frame's transform and view.
bool IsOccluded(GpuView view, GpuInstance instance, GpuMesh mesh, TextureRef depth_pyramid, uint depth_pyramid_levels, bool is_early_phase)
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
            + select(bool3((i & 1u) != 0u, (i & 2u) != 0u, (i & 4u) != 0u), float3(1.0), float3(-1.0)) * mesh.aabb_half_extents;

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
// 8 is about 2 pixels for each triangle that shows.
static const float MIN_DISC_PIXELS_PER_TRIANGLE = 8.0;

// The most indices that a level of an instance may have in a view whose pixels are pixel_metres across at the
// instance: a finer level has triangles smaller than the pixels can show (Nanite aims at about one triangle for each
// pixel). A level's error does not say this for foliage: its leaves are many small parts, and a level with half of
// their triangles is far off from the mesh, so its error allows it only when the tree is as small as its impostor.
float GetMaxIndices(float bounding_radius, float scale, float pixel_metres)
{
    float radius = bounding_radius * scale / max(pixel_metres, 1e-9);
    return 3.0 * Pi * radius * radius / MIN_DISC_PIXELS_PER_TRIANGLE;
}

// The indices that an instance draws into a map whose texels are texel metres across: the coarsest level whose error,
// times the instance's largest scale, is under the texel times the pixel error. With follows_camera, the level is
// never finer than the camera's. A map that is kept across frames outlasts the camera's place, so it does not follow
// the camera.
InstanceIndices GetInstanceIndicesForTexel(GpuView view, CullConstants constants, GpuInstance instance, GpuMesh mesh, float texel, bool follows_camera)
{
    // A bias of 0 gives the finest level.
    InstanceIndices indices = GetInstanceIndices(view, constants, instance, mesh, false, follows_camera ? 1.0 : 0.0, 1.0);
    indices.isImpostor = IsImpostor(constants, instance, mesh, texel, 1.0);
    if (constants.lods.id == 0u || !indices.isDrawn || indices.isImpostor)
        return indices;

    uint level_count = LoadLodCount(constants.lods, instance.mesh);
    if (level_count == 0u)
        return indices;

    float4x3 m = instance.world_from_local;
    float scale = max(max(length(m[0]), length(m[1])), length(m[2]));
    float max_indices = GetMaxIndices(mesh.bounding_radius, scale, texel);
    for (uint level = level_count - 1u; level > indices.level; level--)
    {
        GpuMeshLod lod = LoadLod(constants.lods, instance.mesh, level);
        if (texel * constants.lod_pixel_error >= lod.error * scale
            || float(LoadLod(constants.lods, instance.mesh, level - 1u).index_count) > max_indices)
        {
            indices.first_index = lod.first_index;
            indices.index_count = lod.index_count;
            indices.level = level;
            return indices;
        }
    }

    return indices;
}

// Whether an instance draws as its impostor into a view whose pixels are texel metres across where it is: when its
// bounding sphere covers fewer of them than impostor_magnification times the texels of a view of its atlas.
bool IsImpostor(CullConstants constants, GpuInstance instance, GpuMesh mesh, float texel, float magnification)
{
    if (constants.impostors.id == 0u)
        return false;

    float frame_texels = constants.impostors[instance.mesh].frame_texels;
    float4x3 m = instance.world_from_local;
    float scale = max(max(length(m[0]), length(m[1])), length(m[2]));
    return frame_texels > 0.0 && 2.0 * mesh.bounding_radius * scale < frame_texels * texel * magnification;
}

// The metres across a pixel of a camera's view at the near side of an instance's bounding sphere: one pixel at the
// distance d from the camera is d * tan(fov / 2) * 2 / height in the world.
float GetPixelMetres(GpuView view, GpuInstance instance, GpuMesh mesh)
{
    float3 center = mul(float4(mesh.aabb_center, 1.0), instance.world_from_local);
    float4x3 m = instance.world_from_local;
    float scale = max(max(length(m[0]), length(m[1])), length(m[2]));
    float d = max(0.0, distance(view.world_position, center) - mesh.bounding_radius * scale);
    // clip_from_view[1][1] is 1 / tan(fov / 2).
    return d * (2.0 / (view.clip_from_view[1][1] * view.viewport.w));
}

// The indices that an instance draws. With levels of detail, it is the coarsest level whose error is under the pixel
// error on screen, as meshoptimizer's README picks a level: the error in the world is the level's error times the
// instance's largest scale. With has_impostor, an instance small enough on screen draws as its impostor.
InstanceIndices GetInstanceIndices(GpuView view, CullConstants constants, GpuInstance instance, GpuMesh mesh, bool has_impostor, float bias, float magnification)
{
    InstanceIndices indices = { mesh.first_index, mesh.index_count, 0u, true, false };
    float e = GetPixelMetres(view, instance, mesh) * constants.picture_pixel_scale * bias;
    if (has_impostor && IsImpostor(constants, instance, mesh, e, magnification))
    {
        indices.isImpostor = true;
        return indices;
    }

    if (constants.lods.id == 0u)
        return indices;

    uint level_count = LoadLodCount(constants.lods, instance.mesh);
    // A mesh whose levels are not on the GPU yet draws itself: the loop below needs one level.
    if (level_count == 0u)
        return indices;

    float4x3 m = instance.world_from_local;
    float scale = max(max(length(m[0]), length(m[1])), length(m[2]));
    float max_indices = e > 0.0 ? GetMaxIndices(mesh.bounding_radius, scale, e) : 1e30;
    for (uint level = level_count - 1u; level > 0u; level--)
    {
        GpuMeshLod lod = LoadLod(constants.lods, instance.mesh, level);
        if (e * constants.lod_pixel_error >= lod.error * scale
            || float(LoadLod(constants.lods, instance.mesh, level - 1u).index_count) > max_indices)
        {
            indices.first_index = lod.first_index;
            indices.index_count = lod.index_count;
            indices.level = level;
            return indices;
        }
    }

    GpuMeshLod finest = LoadLod(constants.lods, instance.mesh, 0u);
    indices.first_index = finest.first_index;
    indices.index_count = finest.index_count;
    return indices;
}

// Keeps an instance in a list: counts it into its key, and notes its key and its place there for ScatterInstances.
// An impostor's key is its batch's impostor key.
void keep_instance(CullConstants constants, uint list, uint instance_index, GpuInstance instance, InstanceIndices indices)
{
    uint key = indices.isImpostor ? constants.draw_count + instance.batch : instance.group * MAX_LEVELS + indices.level;
    uint place = constants.key_counts.InterlockedAdd((list * get_key_count(constants) + key) * 4u, 1u);
    constants.kept[list * constants.instance_count + instance_index] = uint2(key, place);
}

// Notes that a list does not keep an instance.
void drop_instance(CullConstants constants, uint list, uint instance_index)
{
    constants.kept[list * constants.instance_count + instance_index] = uint2(NOT_KEPT, 0u);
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

    InstanceIndices indices = GetInstanceIndices(view, constants, instance, mesh, true, 1.0, constants.impostor_magnification);
    if (!indices.isDrawn)
    {
        drop_instance(constants, EARLY_LIST, instance_index);
        return;
    }

    TextureRef depth_pyramid = { GetPassHeader().y };
    bool is_prepass = (constants.batches[instance.batch].flags & BATCH_FLAGS_PREPASS_BIT) != 0u;
    if (is_prepass && (depth_pyramid.id == 0u || !IsOccluded(view, instance, mesh, depth_pyramid, constants.depth_pyramid_levels, true)))
    {
        keep_instance(constants, EARLY_LIST, instance_index, instance, indices);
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
// the late list.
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

    keep_instance(constants, LATE_LIST, instance_index, instance, GetInstanceIndices(view, constants, instance, mesh, true, 1.0, constants.impostor_magnification));
}

// Bittner et al.'s shadow caster culling (GpuCulling/ReceiverMask.slang): whether the light-space bounding rectangle of
// the instance's box covers a texel of the shadow view's receiver mask, so that its shadow can fall on a surface that
// the camera sees. A box with a corner behind a perspective light view keeps the instance, as its rectangle is not
// bounded.
bool CastsOnVisibleReceiver(CullConstants constants, uint light_view, GpuInstance instance, GpuMesh mesh)
{
    float4x4 clip_from_world = get_light_clip_from_world(constants.light_clip_from_world, constants.fitted_cascades, constants.fitted_cascade_count, light_view);
    float2 uv_min = float2(1e30);
    float2 uv_max = float2(-1e30);
    for (uint i = 0u; i < 8u; i += 1u)
    {
        float3 local_pos = mesh.aabb_center
            + select(bool3((i & 1u) != 0u, (i & 2u) != 0u, (i & 4u) != 0u), float3(1.0), float3(-1.0)) * mesh.aabb_half_extents;
        float4 clip = mul(float4(mul(float4(local_pos, 1.0), instance.world_from_local), 1.0), clip_from_world);
        if (clip.w <= 0.0)
            return true;

        float2 uv = ndc_to_uv(clip.xy / clip.w);
        uv_min = min(uv_min, uv);
        uv_max = max(uv_max, uv);
    }

    return covers_receivers(constants.receiver_masks, light_view, uv_min, uv_max);
}

// The culling of the views of the lights, by their frustums alone: the shadow views first, then the sky's occlusion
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
    GpuInstance instance = constants.instances[instance_index];
    bool is_kept = light_view < constants.shadow_view_count
        ? (instance.flags & MESH_FLAGS_SHADOW_CASTER_BIT) != 0u
        : (constants.batches[instance.batch].flags & BATCH_FLAGS_REFLECTIVE_BIT) != 0u;
    if (!is_kept)
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    GpuMesh mesh = constants.meshes[instance.mesh];
    float4 planes[6] = constants.light_views[light_view].planes;
    float texel = constants.light_texels[light_view];
    float min_radius = LIGHT_VIEW_MIN_CASTER_RADIUS;
    if (light_view < constants.fitted_cascade_count)
    {
        FittedCascade fitted = constants.fitted_cascades[light_view];
        planes = fitted.planes;
        texel = fitted.texel_size;
        min_radius = fitted.min_caster_radius;
    }

    float4x3 world = instance.world_from_local;
    float radius = mesh.bounding_radius * max(max(length(world[0]), length(world[1])), length(world[2]));
    if (radius < min_radius || !IsInFrustum(planes, instance, mesh, 6))
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    // A shadow view keeps only the casters whose shadow can fall on a surface that the camera sees.
    bool is_masked = light_view < constants.masked_view_count && constants.receiver_masks.id != 0u
        && (instance.flags & MESH_FLAGS_NO_FRUSTUM_CULLING_BIT) == 0u;
    if (is_masked && !CastsOnVisibleReceiver(constants, light_view, instance, mesh))
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    // The levels of detail of an orthographic view of the sun follow its texels: a level whose error is under a texel
    // of the map draws the same map, as meshoptimizer's README picks a level by the pixel of the view that it draws
    // into. A view of a point or spot light has the finest texel, so it draws each caster at its finest level: its map
    // is kept across frames. A view with a texel of 0 follows the main view's camera. A shadow view takes its
    // casters SHADOW_LOD_BIAS times coarser, and switches to their impostors that much sooner. It never magnifies an
    // impostor: the camera's impostor_magnification does not reach the shadow maps.
    GpuView view = LoadConstants<GpuView>(constants.view);
    bool has_impostor = light_view < constants.shadow_view_count;
    float bias = has_impostor ? SHADOW_LOD_BIAS : 1.0;
    InstanceIndices indices = texel > 0.0
        ? GetInstanceIndicesForTexel(view, constants, instance, mesh, texel * bias, light_view < constants.masked_view_count || light_view >= constants.shadow_view_count)
        : GetInstanceIndices(view, constants, instance, mesh, has_impostor, bias, 1.0);
    indices.isImpostor = indices.isImpostor && has_impostor;
    if (!indices.isDrawn)
    {
        drop_instance(constants, list, instance_index);
        return;
    }

    keep_instance(constants, list, instance_index, instance, indices);
}

// The indices of one level of a mesh: the level's, or the mesh's own without levels of detail. A level the mesh does
// not have draws nothing, as no instance is counted into it.
uint2 GetLevelIndices(CullConstants constants, uint mesh_index, uint level)
{
    GpuMesh mesh = constants.meshes[mesh_index];
    if (constants.lods.id == 0u)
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
// batch's impostor draw, with its count of 0 or 1. The group takes the keys in chunks of BUILD_GROUP_SIZE, and the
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

    GpuBatch batch = constants.batches[batch_index];
    uint key_count = get_key_count(constants);
    uint first_slot = list * constants.instance_count;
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
            uint2 before = thread >= offset ? build_sums[thread - offset] : uint2(0u, 0u);
            GroupMemoryBarrierWithGroupSync();
            build_sums[thread] += before;
            GroupMemoryBarrierWithGroupSync();
        }

        uint2 before = build_sums[thread] - own;
        uint2 chunk = build_sums[BUILD_GROUP_SIZE - 1u];
        if (isKey)
        {
            uint key_base = batch.first_slot + filled + before.y;
            constants.key_bases[at] = key_base;
            if (count > 0u)
            {
                uint mesh_index = constants.group_meshes[key / MAX_LEVELS];
                uint2 indices = GetLevelIndices(constants, mesh_index, key % MAX_LEVELS);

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

    uint impostor_at = list * key_count + constants.draw_count + batch_index;
    uint impostor_count = constants.key_counts.Load<uint>(impostor_at * 4u);
    uint impostor_base = batch.first_slot + filled;
    constants.key_bases[impostor_at] = impostor_base;
    IndirectParametersNonIndexed impostors;
    impostors.vertex_count = IMPOSTOR_VERTEX_COUNT;
    impostors.instance_count = impostor_count;
    impostors.base_vertex = 0u;
    impostors.first_instance = first_slot + impostor_base;
    constants.impostor_arguments[list * constants.batch_count + batch_index] = impostors;
    constants.impostor_counts.Store<uint>((list * constants.batch_count + batch_index) * 4u, impostor_count > 0u ? 1u : 0u);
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

    uint2 kept = constants.kept[list * constants.instance_count + instance_index];
    if (kept.x == NOT_KEPT)
        return;

    uint first_slot = list * constants.instance_count;
    constants.slots[first_slot + constants.key_bases[list * get_key_count(constants) + kept.x] + kept.y] = instance_index;
}
