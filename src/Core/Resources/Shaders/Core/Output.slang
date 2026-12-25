// The last passes of a frame: a view's picture encoded for its target, and the cover of a load. The full-screen
// triangle is a port of Bevy's crates/bevy_core_pipeline/src/fullscreen_vertex_shader.wesl, Bevy v0.20.1, MIT or
// Apache-2.0 (THIRD-PARTY-NOTICES.md).
module "Magic/Core/Output";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;

public struct FullscreenVaryings
{
    public float4 position : SV_Position;
    public float2 uv : TEXCOORD0;
}

// This vertex shader produces the following, when drawn using indices 0..3:
//
//  1 |  0-----x.....2
//  0 |  |  s  |  . ´
// -1 |  x_____x´
// -2 |  :  .´
// -3 |  1´
//    +---------------
//      -1  0  1  2  3
//
// The axes are clip-space x and y. The region marked s is the visible region.
// The digits in the corners of the right-angled triangle are the vertex indices.
//
// The top-left has UV 0,0, the bottom-left has 0,2, and the top-right has 2,0.
// This means that the UV gets interpolated to 1,1 at the bottom-right corner
// of the clip-space rectangle that is at 1,-1 in clip space.
[shader("vertex")]
public FullscreenVaryings DrawFullscreenVertex(uint vertex_index : SV_VertexID)
{
    // See the explanation above for how this works
    float2 uv = float2(float(vertex_index >> 1u), float(vertex_index & 1u)) * 2.0;
    float4 clip_position = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);

    FullscreenVaryings out;
    out.position = clip_position;
    out.uv = uv;
    return out;
}

// What the output shows, as OutputMode in OutputMode.cs numbers it.
public enum OutputMode : uint
{
    // The picture for the display, linear: the target encodes it.
    Display = 0,
    // The lit picture with no post effects: clamped.
    Clamped = 1,
    // A depth, white near and black at the far distance.
    Depth = 2,
    // A motion in UV units.
    Motion = 3,
    // A value that is not a colour, such as a normal: stored in the sRGB target as it is, so a tool reads it back
    // with no curve.
    RawValue = 4,
}

// The twin of EncodeOutputConstants in EncodeOutputConstants.cs.
public struct EncodeOutputConstants
{
    public TextureRef source;
    public SamplerRef sampler;
    public uint mode;
    // The near plane of the view.
    public float near;
    // The bits of each of red, green and blue that the picture keeps, 1 to 8.
    public uint colorBits;
    // Whether a pattern of pixels takes the place of the bands.
    public uint isDithered;
    // How many colours of the palette the picture can show; 0 for each colour.
    public uint paletteCount;
    // How far the threshold of a pixel moves its colour before the palette is read: the step between the colours of
    // the palette.
    public float paletteStep;
    // The colours of the palette, each encoded for the screen.
    public float4 palette[64];
}

// The sRGB colour of a linear colour, for the screen: the inverse of DecodeSrgb, with the constants of the same
// standard (0.0031308, 12.92, 1.055, 0.055 and 2.4).
float3 EncodeSrgb(float3 color)
{
    return select(color <= 0.0031308, color * 12.92, 1.055 * pow(color, 1.0 / 2.4) - 0.055);
}

// The threshold of a pixel in the 4 by 4 ordered dither, more than 0 and less than 1 (Bayer, "An optimum method for
// two-level rendition of continuous-tone pictures", IEEE International Conference on Communications, 1973). The index
// is the bits of x xor y and of y, interleaved and reversed.
float GetDitherThreshold(float2 position)
{
    uint x = uint(position.x) & 3u;
    uint y = uint(position.y) & 3u;
    uint mixed = x ^ y;
    uint index = ((mixed & 1u) << 3u) | ((y & 1u) << 2u) | (mixed & 2u) | ((y & 2u) >> 1u);
    return (float(index) + 0.5) / 16.0;
}

// The picture with few colours: the nearest colour of the palette, or else the colour with fewer bits. With
// dithering, the pixel's threshold moves the colour first, so an area between two colours shows a pattern of both.
float3 ApplyStyle(float3 color, float2 position, EncodeOutputConstants constants)
{
    if (constants.paletteCount == 0u && constants.colorBits >= 8u)
        return color;

    float3 encoded = EncodeSrgb(saturate(color));
    float threshold = constants.isDithered != 0u ? GetDitherThreshold(position) : 0.5;
    if (constants.paletteCount == 0u)
    {
        float levels = float((1u << constants.colorBits) - 1u);
        return DecodeSrgb(floor(encoded * levels + threshold) / levels);
    }

    float3 moved = encoded + (threshold - 0.5) * constants.paletteStep;
    float3 nearest = constants.palette[0].rgb;
    float nearest_distance = 1e9;
    [ForceUnroll]
    for (uint i = 0u; i < 64u; i++)
    {
        float3 offset = moved - constants.palette[i].rgb;
        float distance = dot(offset, offset);
        if (i < constants.paletteCount && distance < nearest_distance)
        {
            nearest = constants.palette[i].rgb;
            nearest_distance = distance;
        }
    }

    return DecodeSrgb(nearest);
}

// The distance in metres at which the depth view turns black.
static const float DepthViewFar = 100.0;

[shader("pixel")]
public float4 EncodeOutputPixel(FullscreenVaryings in) : SV_Target0
{
    EncodeOutputConstants constants = LoadConstants<EncodeOutputConstants>();
    float4 source = constants.source.SampleLevel(constants.sampler, in.uv, 0.0);
    switch ((OutputMode)constants.mode)
    {
    case OutputMode.Clamped:
        return float4(ApplyStyle(saturate(source.rgb), in.position.xy, constants), 1.0);
    case OutputMode.Depth:
    {
        float view_z = source.r > 0.0 ? ToViewZ(source.r, constants.near) : DepthViewFar;
        return float4(float3(saturate(1.0 - view_z / DepthViewFar)), 1.0);
    }
    case OutputMode.Motion:
        return float4(saturate(abs(source.rg) * 50.0), 0.0, 1.0);
    case OutputMode.RawValue:
    {
        // The sRGB curve undone, so that the target's encode stores the value as it is.
        return float4(DecodeSrgb(saturate(source.rgb)), 1.0);
    }
    default:
        return float4(ApplyStyle(source.rgb, in.position.xy, constants), 1.0);
    }
}

// One colour over the window, premultiplied by its opacity. The twin of DrawCoverConstants in DrawCoverConstants.cs.
public struct DrawCoverConstants
{
    public float4 color;
}

[shader("pixel")]
public float4 DrawCoverPixel(FullscreenVaryings in) : SV_Target0
{
    DrawCoverConstants constants = LoadConstants<DrawCoverConstants>();
    return constants.color;
}
