// The lights of a view and their clusters: a port of Bevy's ClusteredLight, DirectionalLight and Lights
// (crates/bevy_pbr/src/render/mesh_view_types.wesl) and of the cluster lookup of
// crates/bevy_pbr/src/render/clustered_forward.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The view z is positive in front of the camera, so view_z_to_z_slice takes the log of view_z, not of -view_z.
// - The cluster tables are always storage buffers: Bevy's AVAILABLE_STORAGE_BUFFER_BINDINGS__GE_3 path.
// - No rect lights, reflection probes, irradiance volumes or decals are clustered, so their ranges stay empty.
// - One directional light: Magic lights a world with one at a time.
module "ForwardRendering/Lights";
import Core.Heap;

public static const uint MAX_DIRECTIONAL_LIGHTS = 1u;
public static const uint MAX_CASCADES_PER_LIGHT = 4u;

// The twin of GpuClusteredLight in Lights.cs.
public struct ClusteredLight
{
    // A spot light's direction (x, z), spot scale and spot offset; a point light's lower right 2x2 of its cube face
    // projection.
    public float4 light_custom_data;
    public float4 color_inverse_square_range;
    public float4 position_radius;
    public uint flags;
    public float shadow_depth_bias;
    public float shadow_normal_bias;
    public float spot_light_tan_angle;
    public float soft_shadow_size;
    public float shadow_map_near_z;
    public uint decal_index;
    public float range;
}

public static const uint POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT = 1u << 0u;
public static const uint POINT_LIGHT_FLAGS_SPOT_LIGHT_Y_NEGATIVE = 1u << 1u;
public static const uint POINT_LIGHT_FLAGS_SPOT_LIGHT_BIT = 1u << 5u;

// The twin of GpuDirectionalCascade in Lights.cs.
public struct DirectionalCascade
{
    public float4x4 clip_from_world;
    public float texel_size;
    public float far_bound;
}

// A cascade of the sun that a shadow gem fits on the GPU in the frame whose depth it fits, which the shading and the
// culling read in place of the cascades that the CPU made: the twin of FittedCascade in ShadowMaps/GpuRows.cs.
public struct FittedCascade
{
    public float4x4 clip_from_world;
    // The planes of the frustum that keeps the casters, each as its normal into the frustum and its distance: left,
    // right, bottom, top, near (none) and far.
    public float4 planes[6];
    public float texel_size;
    public float far_bound;
    // The least radius in metres of a caster's bounding sphere that casts in the cascade.
    public float min_caster_radius;
    public float pad;
}

// The twin of GpuDirectionalLight in Lights.cs.
public struct DirectionalLight
{
    public DirectionalCascade cascades[MAX_CASCADES_PER_LIGHT];
    public float4 color;
    public float3 direction_to_light;
    public uint flags;
    public float soft_shadow_size;
    public float shadow_depth_bias;
    public float shadow_normal_bias;
    public uint num_cascades;
    public float cascades_overlap_proportion;
    public uint depth_texture_base_index;
    public uint decal_index;
    public float sun_disk_angular_size;
    public float sun_disk_intensity;
}

public static const uint DIRECTIONAL_LIGHT_FLAGS_SHADOWS_ENABLED_BIT = 1u << 0u;

// The twin of GpuLights in Lights.cs: Bevy's Lights, with the heap ids of the cluster tables.
public struct Lights
{
    public DirectionalLight directional_lights[MAX_DIRECTIONAL_LIGHTS];
    public float4 ambient_color;
    // The light that no occlusion takes away, for each channel: the indirect diffuse light of a surface is at least
    // its diffuse colour times that light (get_ambient_floor, apply_pbr_lighting). a is 0 for a light in nits, and 1
    // for a part of the light that the eye's adaptation shows as middle grey.
    public float4 ambient_floor;
    public uint4 cluster_dimensions;
    // xy: cluster_dimensions.xy / the view's size; z: cluster_dimensions.z / log(far / near); w:
    // cluster_dimensions.z * log(near) / log(far / near).
    public float4 cluster_factors;
    public uint n_directional_lights;
    public int spot_light_shadowmap_offset;
    public uint ambient_light_flags;
    public uint n_rect_lights;
    public ArrayRef<ClusteredLight> clustered_lights;
    // Two uint4 for each cluster: the offset, then the counts of point, spot, rect lights, reflection probes,
    // irradiance volumes and decals.
    public ArrayRef<uint4> cluster_offsets_and_counts;
    public ArrayRef<uint> clusterable_object_index_lists;
    // One float, the auto exposure in stops of the frame before, which an ambient floor that follows the adaptation
    // reads; 0 for none.
    public BufferRef adapted_exposure;
}

public struct ClusterableObjectIndexRanges
{
    public uint first_point_light_index_offset;
    public uint first_spot_light_index_offset;
    public uint first_rect_light_index_offset;
    public uint first_reflection_probe_index_offset;
    public uint first_irradiance_volume_index_offset;
    public uint first_decal_offset;
    public uint last_clusterable_object_index_offset;
}

public uint view_z_to_z_slice(float2 cluster_factors, uint z_slices, float view_z, bool is_orthographic)
{
    uint z_slice = 0u;
    if (is_orthographic)
    {
        // NOTE: view_z is correct in the orthographic case
        z_slice = uint(max(floor((view_z - cluster_factors.x) * cluster_factors.y), 0.0));
    }
    else
    {
        // NOTE: had to use -view_z to make it positive else log(negative) is nan. Magic's view_z is positive.
        // WGSL saturates the conversion to u32, so a negative slice is 0.
        z_slice = uint(max(log(view_z) * cluster_factors.x - cluster_factors.y + 1.0, 0.0));
    }
    // NOTE: We use min as we may limit the far z plane used for clustering to be closer than
    // the furthest thing being drawn. This means that we need to limit to the maximum cluster.
    return min(z_slice, z_slices - 1u);
}

public uint fragment_cluster_index(uint3 p, uint4 cluster_dimensions)
{
    // NOTE: Restricting cluster index to avoid undefined behavior when accessing uniform buffer
    // arrays based on the cluster index.
    return min((p.y * cluster_dimensions.x + p.x) * cluster_dimensions.z + p.z, cluster_dimensions.w - 1u);
}

public extension Lights
{
    // The cluster that a fragment is in. viewport is the view's pixels, as GpuView's.
    public uint view_fragment_cluster_index(float2 frag_coord, float4 viewport, float view_z, bool is_orthographic)
    {
        uint2 xy = uint2(floor((frag_coord - viewport.xy) * cluster_factors.xy));
        uint z_slice = view_z_to_z_slice(cluster_factors.zw, cluster_dimensions.z, view_z, is_orthographic);
        // NOTE: Restricting cluster index to avoid undefined behavior when accessing uniform buffer
        // arrays based on the cluster index.
        return fragment_cluster_index(uint3(xy, z_slice), cluster_dimensions);
    }

    public ClusterableObjectIndexRanges unpack_clusterable_object_index_ranges(uint cluster_index)
    {
        uint4 offset_and_counts_a = cluster_offsets_and_counts[cluster_index * 2u];
        uint4 offset_and_counts_b = cluster_offsets_and_counts[cluster_index * 2u + 1u];

        // Sum up the counts to produce the range brackets.
        //
        // We could have stored the range brackets in `cluster_offsets_and_counts`
        // directly, but doing it this way makes the logic in this path more
        // consistent with the WebGL 2 path below.
        uint point_light_offset = offset_and_counts_a.x;
        uint spot_light_offset = point_light_offset + offset_and_counts_a.y;
        uint rect_light_offset = spot_light_offset + offset_and_counts_a.z;
        uint reflection_probe_offset = rect_light_offset + offset_and_counts_a.w;
        uint irradiance_volume_offset = reflection_probe_offset + offset_and_counts_b.x;
        uint decal_offset = irradiance_volume_offset + offset_and_counts_b.y;
        uint last_clusterable_offset = decal_offset + offset_and_counts_b.z;
        ClusterableObjectIndexRanges ranges;
        ranges.first_point_light_index_offset = point_light_offset;
        ranges.first_spot_light_index_offset = spot_light_offset;
        ranges.first_rect_light_index_offset = rect_light_offset;
        ranges.first_reflection_probe_index_offset = reflection_probe_offset;
        ranges.first_irradiance_volume_index_offset = irradiance_volume_offset;
        ranges.first_decal_offset = decal_offset;
        ranges.last_clusterable_object_index_offset = last_clusterable_offset;
        return ranges;
    }

    // Returns the index of the clusterable object at the given offset.
    public uint get_clusterable_object_id(uint index) { return clusterable_object_index_lists[index]; }
}
