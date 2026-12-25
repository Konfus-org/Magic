// The lights of a view and their clusters: a port of Bevy's ClusteredLight, DirectionalLight and Lights
// (crates/bevy_pbr/src/render/mesh_view_types.wesl) and of the cluster lookup of
// crates/bevy_pbr/src/render/clustered_forward.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The structs have the names of their C# twins: GpuLight is Bevy's ClusteredLight, GpuDirectionalLight is its
//   DirectionalLight, and GpuLights is its Lights.
// - GpuDirectionalLight holds only what Magic's shaders read of it: the colour, the direction and the shadow biases.
//   Bevy's flags and its other fields are left out, as the gems that draw the sun's shadow and disc keep their own.
// - The view z is positive in front of the camera, so view_z_to_z_slice takes the log of view_z, not of -view_z.
// - The cluster tables are always storage buffers: Bevy's AVAILABLE_STORAGE_BUFFER_BINDINGS__GE_3 path.
// - No reflection probes, irradiance volumes or decals are clustered, so their ranges stay empty, and a light row has
//   a pad where Bevy's has decal_index.
// - area_light_luts is one 3D texture of two slices, where Bevy's is a 2D array of two layers: Magic's textures have
//   no array kind. rect_light of DeferredRendering/PbrLighting.slang reads a layer at the centre of its slice, which
//   gives the same texels.
// - One directional light: Magic lights a world with one at a time.
// - A rect light casts a shadow, which Bevy's does not. Its row holds the biases, the near z and the soft shadow size
//   of a point light at its centre, and get_cube_face_projection gives the projection that a point light's row holds.
// - GpuLights holds the world's ambiance and the world's light on the ground, where Bevy's Lights holds
//   ambient_color: the ambient light and its floor (GpuAmbiance).
module "DeferredRendering/Lights";
import Magic.Core.Heap;

public static const uint MAX_DIRECTIONAL_LIGHTS = 1u;

// The twin of GpuLight in GpuLight.cs: a point, spot or rect light of the world.
public struct GpuLight
{
    // A spot light's direction (x, z), spot scale and spot offset; a point light's lower right 2x2 of its cube face
    // projection; a rect light's rotation, as a quaternion.
    public float4 light_custom_data;
    // For rect lights: the colour times the luminance, and the height in w.
    public float4 color_inverse_square_range;
    // For rect lights: the width in w.
    public float4 position_radius;
    public uint flags;
    public float shadow_depth_bias;
    public float shadow_normal_bias;
    public float spot_light_tan_angle;
    public float soft_shadow_size;
    public float shadow_map_near_z;
    public uint pad0;
    public float range;
}

public extension GpuLight
{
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

    // The lower right 2x2 of the cube face projection of a light that casts its shadow as a point light does. A point
    // light's row holds it. A rect light's row holds its rotation there, so the values come from the near z: those
    // of Bevy's perspective_infinite_reverse(FRAC_PI_2, 1.0, shadow_map_near_z).
    public float4 get_cube_face_projection()
    {
        if ((flags & POINT_LIGHT_FLAGS_RECT_LIGHT_BIT) != 0u)
            return float4(0.0, -1.0, shadow_map_near_z, 0.0);
        return light_custom_data;
    }
}

public static const uint POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT = 1u << 0u;
public static const uint POINT_LIGHT_FLAGS_SPOT_LIGHT_Y_NEGATIVE = 1u << 1u;
public static const uint POINT_LIGHT_FLAGS_RECT_LIGHT_BIT = 1u << 6u;

// A rect light, as unpack_clustered_rect_light of DeferredRendering/PbrLighting.slang decodes it from its row.
public struct RectLight
{
    public float4 color;
    public float3 position;
    public float width;
    public float3 right;
    public float height;
    public float3 up;
    public float range;
}

// The twin of GpuDirectionalLight in GpuDirectionalLight.cs.
public struct GpuDirectionalLight
{
    public float4 color;
    public float3 direction_to_light;
    public float shadow_depth_bias;
    public float shadow_normal_bias;
}

// The twin of GpuAmbiance in GpuAmbiance.cs: the values of one of Core's Ambiance components. Ambiance.cs of Core
// tells what each one is, and gives the defaults.
public struct GpuAmbiance
{
    public float3 color = float3(1.0);
    public float luminance = 0.0;
    public float share = 0.0;
    public float floor = 0.0;
    public float ceiling = 0.0;
}

public extension GpuAmbiance
{
    // The light that reaches each surface from all around, in nits for each channel.
    public float3 GetLight() { return color * luminance; }

    // The floor, which the ambient occlusion darkens, in nits for each channel, when the world's light gives the
    // ground illuminance lux: the indirect diffuse light of a surface is at least its diffuse colour times it
    // (get_ambient and apply_pbr_lighting of DeferredRendering/PbrFunctions.slang).
    public float3 GetFloor(float illuminance) { return color * min(max(share * illuminance, this.floor), ceiling); }
}

// The twin of GpuLights in GpuLights.cs: Bevy's Lights, with the heap ids of the cluster tables.
public struct GpuLights
{
    public GpuDirectionalLight directional_lights[MAX_DIRECTIONAL_LIGHTS];
    // The world's ambiance, which holds where no ambiance of a volume does.
    public GpuAmbiance ambiance;
    // The light that the brightest directional light gives the ground, in lux (GpuWorld.Illuminance).
    public float illuminance;
    public uint4 cluster_dimensions;
    // xy: cluster_dimensions.xy / the view's size; z: cluster_dimensions.z / log(far / near); w:
    // cluster_dimensions.z * log(near) / log(far / near).
    public float4 cluster_factors;
    public uint n_directional_lights;
    public ArrayRef<GpuLight> clustered_lights;
    // Two uint4 for each cluster: the offset, then the counts of point, spot, rect lights, reflection probes,
    // irradiance volumes and decals.
    public ArrayRef<uint4> cluster_offsets_and_counts;
    public ArrayRef<uint> clusterable_object_index_lists;
    // The table of the rect lights (DeferredRendering/PbrLighting.slang): the inverse matrix of the GGX lobe in its
    // first layer, the size of the lobe and its Fresnel term in its second.
    public VolumeRef area_light_luts;
    public SamplerRef area_light_luts_sampler;
}

// Where a cluster's point lights, spot lights, rect lights and the objects after them start in the index lists.
public struct ClusterableObjectIndexRanges
{
    public uint first_point_light_index_offset;
    public uint first_spot_light_index_offset;
    public uint first_rect_light_index_offset;
    public uint first_reflection_probe_index_offset;
}

public extension GpuLights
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
        ranges.first_reflection_probe_index_offset = ranges.first_rect_light_index_offset + offset_and_counts.w;
        return ranges;
    }

    // Returns the index of the clusterable object at the given offset.
    public uint get_clusterable_object_id(uint index) { return clusterable_object_index_lists[index]; }
}
