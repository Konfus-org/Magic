// The ambient occlusion at each surface of a view, written into the renderer's SurfaceOcclusion image: XeGTAO's
// half-size term brought to the pixel with the depth weights of Filament's evaluateSSAO
// (DeferredRendering/HalfSize.slang), for the opaque surface and each transparency layer. The pass runs each frame,
// after XeGTAO's passes and the resolve of the transparency's layers.
//
// The depth of a tap comes from XeGTAO's view-space depths, and the bent normal is weighted with the visibility, then
// turned to the world.
module "AmbientOcclusion/Surfaces";
import Core.Heap;
import Core.Pass;
import View.View;
import DeferredRendering.DepthNormal;
import DeferredRendering.HalfSize;
import DeferredRendering.Layers;

// The twin of SurfaceOcclusionConstants in Constants.cs.
public struct SurfaceOcclusionConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // Each second pixel of the view: rgb its bent normal in view space * 0.5 + 0.5, a its visibility, 1 where nothing
    // occludes it.
    public TextureRef occlusion;
    // The view-space depth of each pixel of occlusion: the first level of XeGTAO's working depths.
    public TextureRef occlusion_depth;
    // The size of occlusion and occlusion_depth in pixels: half the view's, rounded up.
    public uint2 occlusion_size;
    // The image that the pass writes.
    public ImageRef surface_occlusion;
}

// Writes the occlusion of the surface at the depth into the image, at the layer of the pixel: the bent normal * 0.5 +
// 0.5 and the visibility of the half-size texture at the pixel.
void store_point(SurfaceOcclusionConstants constants, GpuView view, uint2 pixel, uint layer, float depth)
{
    float view_depth = view.position_world_to_view(get_world_position(view, int2(pixel), depth)).z;
    HalfSizeTaps taps = GetHalfSizeTaps(int2(pixel), int2(constants.occlusion_size));
    float4 term = float4(0.0);
    float total = 0.0;
    for (uint i = 0u; i < 4u; i++)
    {
        float w = GetHalfSizeWeight(taps.bilinear[i], view_depth, constants.occlusion_depth.Load(taps.pixels[i], 0).x);
        term += constants.occlusion.Load(taps.pixels[i], 0) * w;
        total += w;
    }

    term /= total;
    constants.surface_occlusion.Store(pixel, layer, float4(view.direction_view_to_world(term.rgb * 2.0 - 1.0), term.a));
}

// What WriteSurfaceLayers writes at each layer of a pixel: the occlusion of the surface, and none where no surface is.
extension SurfaceOcclusionConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth) { store_point(this, view, pixel, 0u, depth); }

    void StoreNone(uint2 pixel) { surface_occlusion.Store(pixel, 0u, float4(0.0, 0.0, 0.0, 1.0)); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        store_point(this, view, pixel, layer, depth);
    }
}

// The occlusion at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSurfaceOcclusion(uint3 id : SV_DispatchThreadID)
{
    SurfaceOcclusionConstants constants = LoadConstants<SurfaceOcclusionConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}
