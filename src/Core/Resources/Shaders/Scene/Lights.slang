// The lights of a view and their clusters: a port of Bevy's ClusteredLight, DirectionalLight and Lights
// (crates/bevy_pbr/src/render/mesh_view_types.wesl) and of the cluster lookup of
// crates/bevy_pbr/src/render/clustered_forward.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The view z is positive in front of the camera, so view_z_to_z_slice takes the log of view_z, not of -view_z.
// - The cluster tables are always storage buffers: Bevy's AVAILABLE_STORAGE_BUFFER_BINDINGS__GE_3 path.
// - No rect lights, reflection probes, irradiance volumes or decals are clustered, so their ranges stay empty.
// - One directional light: Magic lights a world with one at a time.
module "Scene/Lights";
import Core.Heap;

public static const uint MAX_DIRECTIONAL_LIGHTS = 1u;

// The twin of GpuClusteredLight in SceneRows.cs.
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
    public uint pad0;
    public uint pad1;

    // A spot light's unit direction, from its x and z and the sign of its y in the flags.
    public float3 get_spot_direction()
    {
        float3 spot_dir = float3(light_custom_data.x, 0.0, light_custom_data.y);
        spot_dir.y = sqrt(max(0.0, 1.0 - spot_dir.x * spot_dir.x - spot_dir.z * spot_dir.z));
        if ((flags & POINT_LIGHT_FLAGS_SPOT_LIGHT_Y_NEGATIVE) != 0u)
            spot_dir.y = -spot_dir.y;
        return spot_dir;
    }

    // A spot light's cone at a point, before it is squared: Filament's listing of a punctual light, with the spot
    // scale and offset found ahead. to_light goes from the point to the light.
    public float get_spot_cone(float3 to_light)
    {
        float cd = dot(-get_spot_direction(), normalize(to_light));
        return saturate(cd * light_custom_data.z + light_custom_data.w);
    }
}

public static const uint POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT = 1u << 0u;
public static const uint POINT_LIGHT_FLAGS_SPOT_LIGHT_Y_NEGATIVE = 1u << 1u;

// A view that a gem writes on the GPU in the frame, which the culling reads in place of the view's row from the CPU:
// the twin of GpuCullView in ShadingRows.cs.
public struct GpuCullView
{
    public float4x4 clip_from_world;
    // The planes of the frustum that keeps the casters, each as its normal into the frustum and its distance: left,
    // right, bottom, top, near (none) and far.
    public float4 planes[6];
    public float texel_size;
    // A value that the gem that writes the view keeps for itself. The culling does not read it.
    public float extra;
    // The least radius in metres of an instance's bounding sphere that the view keeps.
    public float min_radius;
    public float pad;
}

// The twin of GpuDirectionalLight in ViewRows.cs.
public struct DirectionalLight
{
    public float4 color;
    public float3 direction_to_light;
    public uint flags;
    public float soft_shadow_size;
    public float shadow_depth_bias;
    public float shadow_normal_bias;
    public uint pad0;
    public uint pad1;
    public uint pad2;
    public uint pad3;
}

// The twin of GpuLights in ViewRows.cs: Bevy's Lights, with the heap ids of the cluster tables.
public struct Lights
{
    public DirectionalLight directional_lights[MAX_DIRECTIONAL_LIGHTS];
    public float4 ambient_color;
    // The light that no occlusion takes away, for each channel: the indirect diffuse light of a surface is at least
    // its diffuse colour times that light (get_ambient, apply_pbr_lighting). a is 0 for a light in nits, and 1
    // for a part of the light that the eye's adaptation shows as middle grey.
    public float4 ambient_floor;
    public uint4 cluster_dimensions;
    // xy: cluster_dimensions.xy / the view's size; z: cluster_dimensions.z / log(far / near); w:
    // cluster_dimensions.z * log(near) / log(far / near).
    public float4 cluster_factors;
    public uint n_directional_lights;
    public ArrayRef<ClusteredLight> clustered_lights;
    // Two uint4 for each cluster: the offset, then the counts of point, spot, rect lights, reflection probes,
    // irradiance volumes and decals.
    public ArrayRef<uint4> cluster_offsets_and_counts;
    public ArrayRef<uint> clusterable_object_index_lists;
    // One float, the auto exposure in stops of the frame before, which an ambient floor that follows the adaptation
    // reads; 0 for none.
    public BufferRef adapted_exposure;
}

// Where a cluster's point lights, spot lights and the objects after them start in the index lists.
public struct ClusterableObjectIndexRanges
{
    public uint first_point_light_index_offset;
    public uint first_spot_light_index_offset;
    public uint first_rect_light_index_offset;
}

public extension Lights
{
    // The cluster that a fragment is in. viewport is the view's pixels, as GpuView's.
    public uint view_fragment_cluster_index(float2 frag_coord, float4 viewport, float view_z, bool is_orthographic)
    {
        uint2 xy = uint2(floor((frag_coord - viewport.xy) * cluster_factors.xy));
        // Bevy's view_z_to_z_slice. A negative slice is 0, as WGSL saturates the conversion to u32. The far plane of
        // the clusters can be nearer than the furthest thing drawn, so the slice is clamped to the last.
        float slice = is_orthographic
            ? floor((view_z - cluster_factors.z) * cluster_factors.w)
            : log(view_z) * cluster_factors.z - cluster_factors.w + 1.0;
        uint z_slice = min(uint(max(slice, 0.0)), cluster_dimensions.z - 1u);
        // Bevy's fragment_cluster_index, clamped to the last cluster.
        return min((xy.y * cluster_dimensions.x + xy.x) * cluster_dimensions.z + z_slice, cluster_dimensions.w - 1u);
    }

    public ClusterableObjectIndexRanges unpack_clusterable_object_index_ranges(uint cluster_index)
    {
        uint4 offset_and_counts = cluster_offsets_and_counts[cluster_index * 2u];
        ClusterableObjectIndexRanges ranges;
        ranges.first_point_light_index_offset = offset_and_counts.x;
        ranges.first_spot_light_index_offset = ranges.first_point_light_index_offset + offset_and_counts.y;
        ranges.first_rect_light_index_offset = ranges.first_spot_light_index_offset + offset_and_counts.z;
        return ranges;
    }

    // Returns the index of the clusterable object at the given offset.
    public uint get_clusterable_object_id(uint index) { return clusterable_object_index_lists[index]; }
}
