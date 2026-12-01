// The last passes of a frame: a view's picture encoded for its target, and the cover of a load. The full-screen
// triangle is a port of Bevy's crates/bevy_core_pipeline/src/fullscreen_vertex_shader.wesl, Bevy v0.20.1, MIT or
// Apache-2.0 (THIRD-PARTY-NOTICES.md).
module "ForwardRendering/Output";
import Core.Heap;
import Core.Pass;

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

// What the output shows, as OutputMode in Output.cs numbers it.
public enum OutputMode : uint
{
    // The picture for the display, linear: the target encodes it.
    Display = 0,
    // The lit picture with no post effects: clamped.
    Clamped = 1,
    // A part of the surface that the forward pass wrote in place of the light.
    Raw = 2,
    // The prepass depth, white near and black at the far distance.
    Depth = 3,
    // The prepass motion.
    Velocity = 4,
    // A part of the surface that is a value and not a colour, such as the normal: stored in the sRGB target as it is,
    // so a tool reads it back with no curve.
    RawValue = 5,
}

// The sRGB curve undone, so that the target's encode stores the value as it is.
float3 srgb_to_linear(float3 encoded)
{
    return select(encoded <= 0.04045, encoded / 12.92, pow((encoded + 0.055) / 1.055, 2.4));
}

// The twin of OutputConstants in Output.cs.
public struct OutputConstants
{
    public TextureRef source;
    public SamplerRef sampler;
    public uint mode;
    // The near plane of the view, and the distance at which the depth view turns black.
    public float near;
    public float depth_far;
    public uint pad0;
    public uint pad1;
    public uint pad2;
}

[shader("pixel")]
public float4 EncodeOutputPixel(FullscreenVaryings in) : SV_Target0
{
    OutputConstants constants = LoadConstants<OutputConstants>();
    float4 source = constants.source.SampleLevel(constants.sampler, in.uv, 0.0);
    switch ((OutputMode)constants.mode)
    {
    case OutputMode.Clamped:
        return float4(saturate(source.rgb), 1.0);
    case OutputMode.Depth:
    {
        // Reversed depth with no far plane: the view z is the near plane over the depth.
        float view_z = source.r > 0.0 ? constants.near / source.r : constants.depth_far;
        return float4(float3(saturate(1.0 - view_z / constants.depth_far)), 1.0);
    }
    case OutputMode.Velocity:
        return float4(saturate(abs(source.rg) * 50.0), 0.0, 1.0);
    case OutputMode.RawValue:
        return float4(srgb_to_linear(saturate(source.rgb)), 1.0);
    default:
        return float4(source.rgb, 1.0);
    }
}

// The twin of CoverConstants in Output.cs: one colour over the window, premultiplied by its opacity.
public struct CoverConstants
{
    public float4 color;
}

[shader("pixel")]
public float4 DrawCoverPixel(FullscreenVaryings in) : SV_Target0
{
    CoverConstants constants = LoadConstants<CoverConstants>();
    return constants.color;
}
