// The tonemap: a port of the AgX path of Bevy's crates/bevy_core_pipeline/src/tonemapping.wesl and of its fragment
// shader crates/bevy_core_pipeline/src/tonemapping/tonemapping_frag.wesl, with powsafe from
// crates/bevy_render/src/maths.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
// AgX is by Troy Sobotka (https://github.com/sobotka/AgX), in the form of https://github.com/MrLixm/AgXc.
//
// Changes from the source:
// - Only the AgX tonemap is ported (TONEMAP_METHOD_AGX), with its 32 by 32 by 32 LUT, AgX-default_contrast.ktx2. The
//   other tonemaps are not used.
// - The color grading is Bevy's default: no hue rotation, no white balance, no sectional grading, and a post
//   saturation of 1, so those steps are not ported. The exposure in stops is the auto exposure's, which the
//   AutoExposure.slang passes keep in a buffer, in place of view.color_grading.exposure.
// - A compute pass, one thread per pixel of the display picture, in place of a full-screen draw. It reads the source
//   at the pixel's UV with a linear sampler, so a source smaller than the display picture is stretched over it.
// - The last upsample of the bloom (Bevy's bloom node, "Final upsample pass") is done here, before the tonemap: it
//   reads level 0 of the bloom texture with sample_input_3x3_tent and blends it into the source colour with Bevy's
//   blend constant and destination factor. Bevy blends it into the main texture in a pass of its own.
// - The deband dither (DEBAND_DITHER, on by default in Bevy) always runs. The output is linear, as Bevy's, and the
//   forward renderer encodes it into an 8-bit sRGB target.
// - The black level: the encoded colour goes from the black level to 1, in place of from 0 to 1, so no pixel of the
//   display is pure black. It adds no light to the scene. Bevy has no such step.
module "PostEffects/Tonemapping";
import Core.Heap;
import Core.Pass;
import PostEffects.Bloom;

// The twin of TonemappingConstants in Tonemapping.cs.
public struct TonemappingConstants
{
    // The HDR picture, with the camera's exposure.
    public TextureRef source;
    // Linear, clamped: for the source, the bloom and the LUT.
    public SamplerRef sampler;
    // The texture of the bloom's levels.
    public TextureRef bloom;
    // One float: the auto exposure in stops.
    public BufferRef exposure;
    public VolumeRef lut;
    // The display picture, which the pass writes.
    public uint display;
    // The blend constant and the destination factor of the bloom's last upsample.
    public float bloom_constant;
    public float bloom_destination_factor;
    // The darkest colour of the display, in the encoding of this pass (a power of 1 / 2.2). 0 has no black level.
    public float black_r;
    public float black_g;
    public float black_b;
    public uint pad;
}

/// powsafe from bevy_render's maths.wesl.
float3 powsafe(float3 color, float power)
{
    return pow(abs(color), float3(power)) * sign(color);
}

float3 sample_current_lut(TonemappingConstants constants, float3 p)
{
    return constants.lut.SampleLevel(constants.sampler, p, 0.0).rgb;
}

// -------------------------------
// ------------- AgX -------------
// -------------------------------
// By Troy Sobotka
// https://github.com/MrLixm/AgXc
// https://github.com/sobotka/AgX

/*
    Output log domain encoded data.
    Similar to OCIO lg2 AllocationTransform.
    ref[0]
*/
float3 convertOpenDomainToNormalizedLog2_(float3 color, float minimum_ev, float maximum_ev)
{
    float in_midgray = 0.18;

    // remove negative before log transform
    float3 normalized_color = max(float3(0.0), color);
    // avoid infinite issue with log -- ref[1]
    normalized_color = select(normalized_color < float3(0.00003051757), 0.00001525878 + normalized_color, normalized_color);
    normalized_color = clamp(log2(normalized_color / in_midgray), float3(minimum_ev), float3(maximum_ev));
    float total_exposure = maximum_ev - minimum_ev;

    return (normalized_color - minimum_ev) / total_exposure;
}

/*=================
    Main processes
=================*/

/// Prepare the data for display encoding. Converted to log domain.
float3 applyAgXLog(float3 Image)
{
    float3 prepared_image = max(float3(0.0), Image); // clamp negatives
    float r = dot(prepared_image, float3(0.84247906, 0.0784336, 0.07922375));
    float g = dot(prepared_image, float3(0.04232824, 0.87846864, 0.07916613));
    float b = dot(prepared_image, float3(0.04237565, 0.0784336, 0.87914297));
    prepared_image = float3(r, g, b);

    prepared_image = convertOpenDomainToNormalizedLog2_(prepared_image, -10.0, 6.5);

    prepared_image = clamp(prepared_image, float3(0.0), float3(1.0));
    return prepared_image;
}

float3 applyLUT3D(TonemappingConstants constants, float3 Image, float block_size)
{
    return sample_current_lut(constants, Image * ((block_size - 1.0) / block_size) + 0.5 / block_size).rgb;
}

/// Source: Advanced VR Rendering, GDC 2015, Alex Vlachos, Valve, Slide 49
/// https://media.steampowered.com/apps/valve/2015/Alex_Vlachos_Advanced_VR_Rendering_GDC2015.pdf
float3 screen_space_dither(float2 frag_coord)
{
    float3 dither = float3(dot(float2(171.0, 231.0), frag_coord));
    dither = frac(dither.rgb / float3(103.0, 71.0, 97.0));
    return (dither - 0.5) / 255.0;
}

float4 tone_mapping(TonemappingConstants constants, float4 in, float exposure)
{
    float3 color = max(in.rgb, float3(0.0));

    // If we're not doing sectional color grading, the exposure might still need
    // to be applied, for example when using auto exposure.
    color = color * powsafe(float3(2.0), exposure);

    // tone_mapping
    color = applyAgXLog(color);
    color = applyLUT3D(constants, color, 32.0);

    return float4(color, in.a);
}

// Bevy's tonemapping fragment shader, with the bloom's last upsample before it.
[shader("compute")]
[numthreads(8, 8, 1)]
public void Tonemap(uint3 id : SV_DispatchThreadID)
{
    TonemappingConstants constants = LoadConstants<TonemappingConstants>();
    StorageRef display = { constants.display, 0u };
    uint2 size = display.GetSize();
    if (any(id.xy >= size))
        return;

    float2 uv = (float2(id.xy) + 0.5) / float2(size);
    float4 hdr_color = constants.source.SampleLevel(constants.sampler, uv, 0.0);

    // The bloom's final upsample pass, blended as Bevy's blend state does.
    // A bloom constant of 0 has no bloom, as when the bloom's shaders failed: its texture is not read.
    if (constants.bloom_constant > 0.0)
    {
        float3 bloom = sample_input_3x3_tent(constants.bloom, constants.sampler, 0u, uv);
        hdr_color.rgb = bloom * constants.bloom_constant + hdr_color.rgb * constants.bloom_destination_factor;
    }

    float exposure = constants.exposure.Load<float>(0u);
    float3 output_rgb = tone_mapping(constants, hdr_color, exposure).rgb;

    output_rgb = powsafe(output_rgb.rgb, 1.0 / 2.2);
    float3 black = float3(constants.black_r, constants.black_g, constants.black_b);
    output_rgb = black + (1.0 - black) * output_rgb;
    output_rgb = output_rgb + screen_space_dither(float2(id.xy) + 0.5);
    // This conversion back to linear space is required because our output texture format is
    // SRGB; the GPU will assume our output is linear and will apply an SRGB conversion.
    output_rgb = powsafe(output_rgb.rgb, 2.2);

    display.Store(id.xy, float4(output_rgb, hdr_color.a));
}
