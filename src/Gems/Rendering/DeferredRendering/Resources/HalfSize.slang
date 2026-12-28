// Brings a texture of half the view's size to a pixel of the view: a port of the weights of the high quality branch
// of evaluateSSAO in shaders/src/surface_ambient_occlusion.fs, Google's Filament v1.82.0, Apache-2.0
// (https://github.com/google/filament/blob/v1.82.0/shaders/src/surface_ambient_occlusion.fs,
// THIRD-PARTY-NOTICES.md). The four pixels of the texture about the pixel of the view
// are weighted by their place and by how near their depth is to the depth of the surface, so that a value does not
// cross an edge.
//
// Changes from the source:
// - The taps are four loads, where the source gathers them.
// - The caller loads the depth of each tap, in metres of view space, where the source unpacks two channels.
// - A pixel of the texture holds the pixel of the view at 2 times its place, so a pixel of the view at an even
//   place reads its own value.
module "DeferredRendering/HalfSize";

// 1 / Filament's default AmbientOcclusionOptions::bilateralThreshold of 0.05 m: a tap this far in depth from a
// surface 1 m away has no weight. Magic: the distance grows with the depth of the surface, because the depth
// between two pixels of a slope does. With the source's fixed distance, a slope far from the camera loses each tap.
static const float HALF_SIZE_EDGE_DISTANCE = 20.0;

// The four pixels of a half-size texture about a pixel of the view, and the weight of each by its place.
public struct HalfSizeTaps
{
    public int2 pixels[4];
    public float4 bilinear;
}

// The taps of pixel, a pixel of the view, in a texture of size pixels.
public HalfSizeTaps GetHalfSizeTaps(int2 pixel, int2 size)
{
    int2 base = pixel / 2;
    float2 f = float2(pixel - base * 2) * 0.5;
    int2 last = size - 1;
    HalfSizeTaps taps;
    taps.pixels[0] = base;
    taps.pixels[1] = min(base + int2(1, 0), last);
    taps.pixels[2] = min(base + int2(0, 1), last);
    taps.pixels[3] = min(base + int2(1, 1), last);
    taps.bilinear = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);
    return taps;
}

// The weight of a tap: its weight by its place, times how near tap_depth is to view_depth, the depth of the surface.
public float GetHalfSizeWeight(float bilinear, float view_depth, float tap_depth)
{
    float w = (view_depth - tap_depth) * HALF_SIZE_EDGE_DISTANCE / max(view_depth, 1.0);
    return max(1e-6, 1.0 - w * w) * bilinear;
}
