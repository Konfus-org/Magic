// The ambient occlusion at each surface of a view, written into the renderer's SurfaceOcclusion image: CACAO's
// half-size visibility brought to the pixel with the depth weights of Filament's evaluateSSAO
// (DeferredRendering/HalfSize.slang), for the opaque surface and each transparency layer. The pass runs each frame,
// after CACAO's passes and the resolve of the transparency's layers.
//
// The depth of a tap comes from CACAO's view-space depths. CACAO has no bent normal, so the direction of the light is
// the normal of the surface.
module "AmbientOcclusion/SurfaceOcclusion";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import AmbientOcclusion.CACAO;
import DeferredRendering.GBuffer;
import DeferredRendering.HalfSize;
import DeferredRendering.Layers;

// The twin of WriteSurfaceOcclusionConstants in WriteSurfaceOcclusionConstants.cs.
public struct WriteSurfaceOcclusionConstants
{
    public ViewRef view;
    // The depth and the world normal of the prepass.
    public TextureRef depth;
    public TextureRef normal;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // Each second pixel of the view: its visibility, 1 where nothing occludes it.
    public TextureRef occlusion;
    // The view-space depths of the same pixels in CACAO's four layers, and the pixels from a layer to the next.
    public TextureRef deinterleaved_depth;
    public uint2 layer_stride;
    // The size of occlusion in pixels: half the view's, rounded up.
    public uint2 occlusion_size;
    // The image that the pass writes.
    public ImageRef surface_occlusion;
}

// Writes the occlusion of the surface with the normal N at the depth into the image, at the layer of the pixel.
void StorePoint(WriteSurfaceOcclusionConstants constants, GpuView view, uint2 pixel, uint layer, float depth, float3 N)
{
    float view_depth = view.depth_ndc_to_view_z(depth);
    HalfSizeTaps taps = GetHalfSizeTaps(int2(pixel), int2(constants.occlusion_size));
    float visibility = 0.0;
    float total = 0.0;
    for (uint i = 0u; i < 4u; i++)
    {
        uint2 tap = uint2(taps.pixels[i]);
        float tap_depth = LoadHalfSizeDepth(constants.deinterleaved_depth, constants.layer_stride, tap);
        float weight = GetHalfSizeWeight(taps.bilinear[i], view_depth, tap_depth);
        visibility += constants.occlusion.Load(tap, 0).x * weight;
        total += weight;
    }

    constants.surface_occlusion.Store(pixel, layer, float4(N, visibility / total));
}

// What WriteSurfaceLayers writes at each layer of a pixel: the occlusion of the surface, and none where no surface is.
extension WriteSurfaceOcclusionConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        StorePoint(this, view, pixel, 0u, depth, DecodeNormal(normal.Load(pixel, 0).xyz));
    }

    void StoreNone(uint2 pixel) { surface_occlusion.Store(pixel, 0u, float4(0.0, 0.0, 0.0, 1.0)); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        StorePoint(this, view, pixel, layer, depth, N);
    }
}

// The occlusion at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSurfaceOcclusion(uint3 id : SV_DispatchThreadID)
{
    WriteSurfaceOcclusionConstants constants = LoadConstants<WriteSurfaceOcclusionConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}
