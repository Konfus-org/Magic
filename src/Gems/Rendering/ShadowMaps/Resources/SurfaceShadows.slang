// The shadows of the point, spot and rect lights at each surface of a view, written into the LocalLightVisibility
// image that a renderer's shading reads: a channel for each light by the rule of
// DeferredRendering/LightVisibility.slang. The pass runs each frame, after the prepass, the maps and the resolve of the
// transparency's layers.
module "ShadowMaps/SurfaceShadows";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import DeferredRendering.Lights;
import DeferredRendering.DepthNormal;
import DeferredRendering.PbrLighting;
import DeferredRendering.LightVisibility;
import DeferredRendering.Layers;
import DeferredRendering.GBuffer;
import ShadowMaps.Shadows;

// The twin of WriteSurfaceShadowsConstants in WriteSurfaceShadowsConstants.cs.
public struct WriteSurfaceShadowsConstants
{
    public ViewRef view;
    // The depth and the normal of the prepass.
    public TextureRef depth;
    public TextureRef normal;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // The constants of the maps.
    public ShadowsRef shadows;
    // The world's point, spot and rect lights, and the indices of those that cast a shadow, in the order of the
    // world's lights: the points first, then the spots, then the rects, which their rows mark.
    public ArrayRef<GpuLight> lights;
    public ArrayRef<uint> shadowed_lights;
    public uint shadowed_points;
    public uint shadowed_count;
    // The image that the pass writes.
    public ImageRef local_light_visibility;
}

// Whether a rect light can light a surface with the normal N at world_position: false only where its light is 0. The
// rectangle lights its front alone, as the backface test of rect_light finds it. It is inside the sphere through its
// corners, so a part of it can be above the surface's horizon while its centre is not more than that radius below.
bool can_rect_light(GpuLight row, float3 world_position, float3 N)
{
    RectLight light = unpack_clustered_rect_light(row);
    float3 to_light = light.position - world_position;
    if (dot(cross(light.up, light.right), to_light) >= 0.0)
        return false;

    return dot(N, to_light) > -0.5 * length(float2(light.width, light.height));
}

// Whether a point, spot or rect light can light a surface with the normal N at world_position: false only where its
// light is 0, so that the shading reads no shadow that the pass did not fetch. A point or spot light is a sphere, so a
// part of it is above the surface's horizon while its centre is not more than its radius below.
bool can_light(GpuLight light, bool is_spot, float3 world_position, float3 N)
{
    if ((light.flags & POINT_LIGHT_FLAGS_RECT_LIGHT_BIT) != 0u)
        return can_rect_light(light, world_position, N);

    float3 to_light = light.position_radius.xyz - world_position;
    if (dot(N, to_light) <= -light.position_radius.w)
        return false;

    if (!is_spot)
        return true;

    return light.get_spot_cone(to_light) > 0.0;
}

// Writes the shadows of the lights at a surface into the image, at the layer of the pixel. N is the normal that lights
// the surface.
void store_shadows(
    WriteSurfaceShadowsConstants constants,
    GpuView view,
    uint2 pixel,
    uint layer,
    float depth,
    float3 N)
{
    float3 world_position = get_world_position(view, int2(pixel), depth);
    // The normal of the surface itself, which the shadow bias takes. An opaque surface has it from the depths, which
    // costs reads of the depth: the first light that reads a shadow works it out.
    float3 world_normal = N;
    bool has_world_normal = layer != 0u;
    float4 frag_position = float4(world_position, 1.0);
    float2 frag_coord = float2(pixel) + 0.5;
    float4 mask = float4(1.0);
    uint channel = 0u;
    for (uint i = 0u; i < constants.shadowed_count && channel < LOCAL_SHADOW_CHANNELS; i++)
    {
        uint light_id = constants.shadowed_lights[i];
        GpuLight light = constants.lights[light_id];
        if (!has_shadow_channel(light, world_position))
            continue;

        uint taken = channel++;
        // The rects come after the spots. A rect light takes the shadow of a point light at its centre.
        bool is_spot = i >= constants.shadowed_points && (light.flags & POINT_LIGHT_FLAGS_RECT_LIGHT_BIT) == 0u;
        if (!can_light(light, is_spot, world_position, N))
            continue;

        if (!has_world_normal)
        {
            world_normal = get_depth_normal(view, constants.depth, int2(pixel), depth);
            has_world_normal = true;
        }

        mask[taken] = is_spot
            ? fetch_spot_shadow(constants.shadows, light_id, light, frag_position, world_normal,
                light.shadow_map_near_z, frag_coord, view.frame_count)
            : fetch_point_shadow(constants.shadows, light_id, light, frag_position, world_normal, frag_coord,
                view.frame_count);
    }

    constants.local_light_visibility.Store(pixel, layer, mask);
}

// What WriteSurfaceLayers writes at each layer of a pixel: the shadows of the lights at the surface.
extension WriteSurfaceShadowsConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        float3 N = DecodeNormal(normal.Load(int2(pixel), 0).xyz);
        store_shadows(this, view, pixel, 0u, depth, N);
    }

    // Where no surface is, no light is shadowed.
    void StoreNone(uint2 pixel) { local_light_visibility.Store(pixel, 0u, float4(1.0)); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        store_shadows(this, view, pixel, layer, depth, N);
    }
}

// The shadows of the lights at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after
// it for the transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSurfaceShadows(uint3 id : SV_DispatchThreadID)
{
    WriteSurfaceShadowsConstants constants = LoadConstants<WriteSurfaceShadowsConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}
