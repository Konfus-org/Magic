// The sun's shadow at each surface of a view, written into the DirectionalVisibility image that a renderer's shading
// reads: the shadow of the sun's cascades, and its screen-space shadow at the opaque surfaces. The pass runs each
// frame, after the prepass, the maps and the resolve of the transparency's layers.
module "CascadedShadows/SunShadows";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import Magic.World.World;
import DeferredRendering.Lights;
import DeferredRendering.DepthNormal;
import DeferredRendering.Layers;
import DeferredRendering.GBuffer;
import CascadedShadows.Cascades;

// The twin of WriteSunShadowsConstants in WriteSunShadowsConstants.cs.
public struct WriteSunShadowsConstants
{
    public ViewRef view;
    // The depth and the normal of the prepass.
    public TextureRef depth;
    public TextureRef normal;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // The constants of the cascades.
    public CascadesRef cascades;
    // The directional light.
    public GpuDirectionalLight sun;
    // The image that the pass writes.
    public ImageRef directional_visibility;
    // The sun's screen-space shadow at the opaque surfaces (CascadedShadows/ScreenSpaceShadows.slang); 0 for none.
    public TextureRef screen_space_shadow;
}

// Writes the sun's shadow at a surface into the image, at the layer of the pixel. N is the normal that lights the
// surface.
void store_sun_shadow(
    WriteSunShadowsConstants constants,
    GpuView view,
    uint2 pixel,
    uint layer,
    float depth,
    float3 N,
    uint mesh_flags)
{
    float light = 1.0;
    GpuDirectionalLight sun = constants.sun;
    bool is_facing_light = dot(N, sun.direction_to_light) > 0.0;
    // Bevy's transmitted shadow: a porous face that points away from the light takes the shadow of its back, with its
    // normal turned over, for the light that goes through it (diffuse transmission,
    // DeferredRendering/PbrFunctions.slang). Bevy takes it for a mesh with TransmittedShadowReceiver; here a porous
    // mesh takes it.
    if (is_facing_light || (mesh_flags & MESH_FLAGS_POROUS_BIT) != 0u)
    {
        float3 world_position = get_world_position(view, int2(pixel), depth);
        float view_z = view.position_world_to_view(world_position).z;
        // The normal of the surface itself, which the shadow bias takes. An opaque surface has it from the depths,
        // which costs reads of the depth, so only a surface that reads the shadow works it out.
        float3 world_normal = layer == 0u ? get_depth_normal(view, constants.depth, int2(pixel), depth) : N;
        light = fetch_directional_shadow(constants.cascades, sun, float4(world_position, 1.0),
            is_facing_light ? world_normal : -world_normal, view_z, float2(pixel) + 0.5, view.frame_count);
    }

    // The shadows that are smaller than a texel of the cascades, such as the shade of a row of needles on the row
    // below it. The screen-space shadow has the depth of the opaque surfaces alone.
    if (layer == 0u && constants.screen_space_shadow.id != 0u)
        light *= constants.screen_space_shadow.Load(pixel, 0u).r;

    constants.directional_visibility.Store(pixel, layer, float4(light));
}

// What WriteSurfaceLayers writes at each layer of a pixel: the sun's shadow at the surface.
extension WriteSunShadowsConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        // The normal of the G-buffer, and the porous flag that it holds.
        float4 encoded_normal = normal.Load(int2(pixel), 0);
        float3 N = DecodeNormal(encoded_normal.xyz);
        uint flags = is_porous_normal_flag(encoded_normal.a) ? MESH_FLAGS_POROUS_BIT : 0u;
        store_sun_shadow(this, view, pixel, 0u, depth, N, flags);
    }

    // Where no surface is, nothing shadows the sun.
    void StoreNone(uint2 pixel) { directional_visibility.Store(pixel, 0u, float4(1.0)); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        store_sun_shadow(this, view, pixel, layer, depth, N, mesh_flags);
    }
}

// The sun's shadow at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for
// the transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSunShadows(uint3 id : SV_DispatchThreadID)
{
    WriteSunShadowsConstants constants = LoadConstants<WriteSunShadowsConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}

// The CascadedShadows.Cascades debug view, over the base colour that the shading draws for it: Bevy's
// cascade_debug_visualization, as the premultiplied colour of the cascade at each opaque surface. The header's x is
// the constants.
[shader("pixel")]
public float4 DrawCascadesPixel(float4 position : SV_Position) : SV_Target0
{
    WriteSunShadowsConstants constants = LoadConstants<WriteSunShadowsConstants>();
    int2 pixel = int2(position.xy);
    float depth = constants.depth.Load(pixel, 0).r;
    if (depth <= 0.0)
        discard;

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float view_z = view.position_world_to_view(get_world_position(view, pixel, depth)).z;
    return float4(cascade_debug_visualization(float3(0.0), constants.cascades, view_z), CASCADE_OVERLAY_ALPHA);
}
