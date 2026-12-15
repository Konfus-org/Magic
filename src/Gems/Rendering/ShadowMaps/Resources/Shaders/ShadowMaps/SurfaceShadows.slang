// The shadows at each surface of a view, written into the images that a renderer's shading reads: the sun's cascades
// and contact shadows into DirectionalVisibility, and the maps of the point, spot and rect lights into
// LocalLightVisibility, a channel for each light by the rule of DeferredRendering/LightVisibility.slang. The pass runs
// each frame, after the prepass, the maps and the resolve of the transparency's layers.
module "ShadowMaps/SurfaceShadows";
import Core.Heap;
import Core.Pass;
import View.View;
import World.World;
import DeferredRendering.Lights;
import DeferredRendering.DepthNormal;
import DeferredRendering.PbrFunctions;
import DeferredRendering.PbrLighting;
import DeferredRendering.LightVisibility;
import DeferredRendering.Layers;
import DeferredRendering.GBuffer;
import ShadowMaps.Shadows;
import ShadowMaps.ContactShadows;

// The twin of SurfaceShadowsConstants in Constants.cs.
public struct SurfaceShadowsConstants
{
    public ViewRef view;
    // The depth and the normal of the prepass.
    public TextureRef depth;
    public TextureRef normal;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // The constants of the maps; 0 for none.
    public ShadowsRef shadows;
    // The contact shadows' mask of the directional light; 0 for none.
    public TextureRef contact_shadows;
    // The world's point, spot and rect lights, and the indices of those that cast a shadow, in the order of the
    // world's lights: the points first, then the spots, then the rects, which their rows mark.
    public ArrayRef<GpuLight> lights;
    public ArrayRef<uint> shadowed_lights;
    public uint shadowed_points;
    public uint shadowed_count;
    // The directional light, which the pass shadows when directional_visibility is written.
    public GpuDirectionalLight sun;
    // The images that the pass writes; none for one that it does not write.
    public ImageRef directional_visibility;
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

// The normal of the flat face under an opaque pixel, towards the viewer, as ddx and ddy find it in a pixel shader:
// the differences of the world positions across the pixel's 2x2 quad. The contact shadows need it:
// their ray starts on the face, not on the smooth surface that N lights.
float3 get_face_normal(SurfaceShadowsConstants constants, GpuView view, uint2 pixel, float3 world_position)
{
    uint2 left = uint2(pixel.x & ~1u, pixel.y);
    uint2 top = uint2(pixel.x, pixel.y & ~1u);
    uint2 right = uint2(left.x + 1u, pixel.y);
    uint2 bottom = uint2(pixel.x, top.y + 1u);
    float3 dx = get_world_position(view, int2(right), constants.depth.Load(int2(right), 0).r)
        - get_world_position(view, int2(left), constants.depth.Load(int2(left), 0).r);
    float3 dy = get_world_position(view, int2(bottom), constants.depth.Load(int2(bottom), 0).r)
        - get_world_position(view, int2(top), constants.depth.Load(int2(top), 0).r);
    float3 face_normal = normalize(cross(dx, dy));
    float3 V = calculate_view(view, float4(world_position, 1.0), view.is_orthographic());
    return dot(face_normal, V) < 0.0 ? -face_normal : face_normal;
}

// Writes the shadows at a surface into each image, at the layer of the pixel. N is the normal that lights the surface,
// world_normal the normal of the surface itself, which the shadow bias takes.
void store_shadows(
    SurfaceShadowsConstants constants,
    GpuView view,
    uint2 pixel,
    uint layer,
    float depth,
    float3 N,
    float3 world_normal,
    uint mesh_flags)
{
    float3 world_position = get_world_position(view, int2(pixel), depth);
    float4 frag_position = float4(world_position, 1.0);
    float2 frag_coord = float2(pixel) + 0.5;

    if (constants.directional_visibility.table != 0u)
    {
        float light = 1.0;
        GpuDirectionalLight sun = constants.sun;
        bool faces_light = dot(N, sun.direction_to_light) > 0.0;
        // Bevy's transmitted shadow: a porous face that points away from the light takes the shadow of its back, with
        // its normal turned over, for the light that goes through it (diffuse transmission,
        // DeferredRendering/PbrFunctions.slang). Bevy takes it for a mesh with TransmittedShadowReceiver; here a porous
        // mesh takes it.
        if (faces_light || (mesh_flags & MESH_FLAGS_POROUS_BIT) != 0u)
        {
            if (constants.shadows.id != 0u)
            {
                float view_z = view.position_world_to_view(world_position).z;
                light = fetch_directional_shadow(constants.shadows, sun, frag_position,
                    faces_light ? world_normal : -world_normal, view_z, frag_coord, view.frame_count);
            }

            // Bevy's contact shadow of the light, where the map leaves it lit. A face that points away from the light
            // takes none, which Bevy does not test: its ray starts inside the mesh and shadows the whole face, while
            // the smooth normal still lights a part of it. A layer of the transparency takes none also: the prepass
            // does not draw it, so the mask at its pixel is that of the surface behind it.
            if (faces_light && layer == 0u && light > 0.0
                && dot(get_face_normal(constants, view, pixel, world_position), sun.direction_to_light) > 0.0)
                light *= get_contact_shadow(constants.contact_shadows, view, frag_coord, world_position);
        }

        constants.directional_visibility.Store(pixel, layer, float4(light));
    }

    if (constants.local_light_visibility.table != 0u)
    {
        float4 mask = float4(1.0);
        uint channel = 0u;
        for (uint i = 0u; i < constants.shadowed_count && channel < LOCAL_SHADOW_CHANNELS; i++)
        {
            uint light_id = constants.shadowed_lights[i];
            GpuLight light = constants.lights[light_id];
            if (!takes_shadow_channel(light, world_position))
                continue;

            uint taken = channel++;
            // The rects come after the spots. A rect light takes the shadow of a point light at its centre.
            bool is_spot = i >= constants.shadowed_points && (light.flags & POINT_LIGHT_FLAGS_RECT_LIGHT_BIT) == 0u;
            if (!can_light(light, is_spot, world_position, N))
                continue;

            mask[taken] = is_spot
                ? fetch_spot_shadow(constants.shadows, light_id, light, frag_position, world_normal,
                    light.shadow_map_near_z, frag_coord, view.frame_count)
                : fetch_point_shadow(constants.shadows, light_id, light, frag_position, world_normal, frag_coord,
                    view.frame_count);
        }

        constants.local_light_visibility.Store(pixel, layer, mask);
    }
}

// Writes the images where no surface is: each one as no shadow changes it.
void store_none(SurfaceShadowsConstants constants, uint2 pixel)
{
    if (constants.directional_visibility.table != 0u)
        constants.directional_visibility.Store(pixel, 0u, float4(1.0));

    if (constants.local_light_visibility.table != 0u)
        constants.local_light_visibility.Store(pixel, 0u, float4(1.0));
}

// What WriteSurfaceLayers writes at each layer of a pixel: the shadows at the surface.
extension SurfaceShadowsConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        // The normal of the G-buffer, and the porous flag that it holds.
        float4 encoded_normal = normal.Load(int2(pixel), 0);
        float3 N = DecodeNormal(encoded_normal.xyz);
        float3 world_normal = get_depth_normal(view, this.depth, int2(pixel), depth);
        uint flags = is_porous_normal_flag(encoded_normal.a) ? MESH_FLAGS_POROUS_BIT : 0u;
        store_shadows(this, view, pixel, 0u, depth, N, world_normal, flags);
    }

    void StoreNone(uint2 pixel) { store_none(this, pixel); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        store_shadows(this, view, pixel, layer, depth, N, N, mesh_flags);
    }
}

// The shadows at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSurfaceShadows(uint3 id : SV_DispatchThreadID)
{
    SurfaceShadowsConstants constants = LoadConstants<SurfaceShadowsConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}

// The ShadowMaps.Cascades debug view, over the base colour that the shading draws for it: Bevy's
// cascade_debug_visualization, as the premultiplied colour of the cascade at each opaque surface. The header's x is
// the constants.
[shader("pixel")]
public float4 DrawCascadesPixel(float4 position : SV_Position) : SV_Target0
{
    SurfaceShadowsConstants constants = LoadConstants<SurfaceShadowsConstants>();
    int2 pixel = int2(position.xy);
    float depth = constants.depth.Load(pixel, 0).r;
    if (depth <= 0.0)
        discard;

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float view_z = view.position_world_to_view(get_world_position(view, pixel, depth)).z;
    return float4(cascade_debug_visualization(float3(0.0), constants.shadows, view_z), CASCADE_OVERLAY_ALPHA);
}
