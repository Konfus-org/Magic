// Bloom: a port of Bevy's crates/bevy_post_process/src/bloom/bloom.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under
// MIT (THIRD-PARTY-NOTICES.md).
//
// Bloom works by creating an intermediate texture with a bunch of mip levels, each half the size of the previous.
// You then downsample each mip (starting with the original texture) to the lower resolution mip under it, going in
// order. You then upsample each mip (starting from the smallest mip) and blend with the higher resolution mip above it
// (ending on the original texture).
//
// References:
// - [COD] - Next Generation Post Processing in Call of Duty -
//   http://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare
// - [PBB] - Physically Based Bloom - https://learnopengl.com/Guest-Articles/2022/Phys.-Based-Bloom
//
// Changes from the source:
// - The passes are compute passes, one thread per texel of the level they write, in place of full-screen draws. The
//   entries are DownsampleBloomFirst, DownsampleBloom and UpsampleBloom.
// - UpsampleBloom blends into the level it writes in the shader, with the blend constant that the pass header gives and
//   a destination factor of One: Bevy's fixed-function blend for its additive composite mode (Constant, One). The
//   last upsample, into the picture, is in the tonemap pass (Tonemapping.slang), which reads level 0 with
//   sample_input_3x3_tent.
// - Only the uniform-scale path (UNIFORM_SCALE) is ported, as Magic has no anamorphic bloom. So the uniforms have no
//   viewport, scale or aspect: the bloom covers the whole picture, and scale is 1.
// - soft_threshold always runs. With a threshold of 0, it returns the colour as it is, so the USE_THRESHOLD variant
//   is not needed.
// - The threshold is of the light after the auto exposure. Bevy's camera exposure scales the picture before its
//   bloom, so Bevy's threshold is of that light; Magic's auto exposure is applied in the tonemap, after the bloom. So
//   soft_threshold scales the threshold by 2 to the minus exposure in stops that the auto exposure keeps: only light
//   far above what the eye is adapted to blooms, in a dark room as in the sun.
// - The 13 taps read one level of the bloom texture with SampleLevel, in place of a view of that level.
// - Each entry takes its samples before it tests that its texel is in the level, and the test is only round the
//   write. A thread past the edge samples for nothing. With the samples after the test, the shader compiler of AMD's
//   driver 26.1.1 (Radeon Graphics) ends the process in vkCreateComputePipelines.
// - tonemapping_luminance, the luminance with the coefficients of Rec. 709, is GetLuminance of Core/Math.slang.
module "PostProcessing/Bloom";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;

// The twin of BloomConstants in BloomConstants.cs: Bevy's BloomUniforms, and the textures.
public struct BloomConstants
{
    // The picture that the first downsample reads.
    public TextureRef source;
    // The texture of the bloom's levels.
    public TextureRef bloom;
    public SamplerRef sampler;
    public float4 threshold_precomputations;
    // One float: the auto exposure in stops, which the threshold follows.
    public BufferRef exposure;
}

// What each pass reads from the header: the constants, the level that it writes, and for an upsample the blend
// constant, as float bits.
struct BloomPass
{
    BloomConstants constants;
    uint level;
    float blend_constant;
}

BloomPass LoadBloomPass()
{
    GpuConstants header = GetPassHeader();
    BloomPass pass;
    pass.constants = LoadConstants<BloomConstants>();
    pass.level = header.y;
    pass.blend_constant = asfloat(header.z);
    return pass;
}

/// https://catlikecoding.com/unity/tutorials/advanced-rendering/bloom/#3.4
float3 soft_threshold(BloomConstants uniforms, float3 color)
{
    // The precomputations in the light of the picture before the auto exposure: x, y and z are lights, w is one over
    // a light.
    float scale = exp2(-uniforms.exposure.Load<float>(0u));
    float4 threshold = uniforms.threshold_precomputations * float4(scale, scale, scale, 1.0 / scale);
    float brightness = max(color.r, max(color.g, color.b));
    float softness = brightness - threshold.y;
    softness = clamp(softness, 0.0, threshold.z);
    softness = softness * softness * threshold.w;
    float contribution = max(brightness - threshold.x, softness);
    contribution /= max(brightness, 0.00001); // Prevent division by 0
    return color * contribution;
}

/// http://graphicrants.blogspot.com/2013/12/tone-mapping.html
float karis_average(float3 color)
{
    // Luminance calculated based on Rec. 709 color primaries.
    // This must be done in *linear* color space.
    float luma = GetLuminance(color) / 4.0;
    return 1.0 / (1.0 + luma);
}

/// [COD] slide 153
float3 sample_input_13_tap(TextureRef input_texture, SamplerRef s, float level, float2 uv, bool is_first_downsample)
{
    // When the bloom scale is uniform, the 13 tap sampling kernel can be expressed with constant offsets.
    Texture2D<float4> input = input_texture.Get();
    SamplerState sampler = s.Get();
    float3 a = input.SampleLevel(sampler, uv, level, int2(-2, 2)).rgb;
    float3 b = input.SampleLevel(sampler, uv, level, int2(0, 2)).rgb;
    float3 c = input.SampleLevel(sampler, uv, level, int2(2, 2)).rgb;
    float3 d = input.SampleLevel(sampler, uv, level, int2(-2, 0)).rgb;
    float3 e = input.SampleLevel(sampler, uv, level).rgb;
    float3 f = input.SampleLevel(sampler, uv, level, int2(2, 0)).rgb;
    float3 g = input.SampleLevel(sampler, uv, level, int2(-2, -2)).rgb;
    float3 h = input.SampleLevel(sampler, uv, level, int2(0, -2)).rgb;
    float3 i = input.SampleLevel(sampler, uv, level, int2(2, -2)).rgb;
    float3 j = input.SampleLevel(sampler, uv, level, int2(-1, 1)).rgb;
    float3 k = input.SampleLevel(sampler, uv, level, int2(1, 1)).rgb;
    float3 l = input.SampleLevel(sampler, uv, level, int2(-1, -1)).rgb;
    float3 m = input.SampleLevel(sampler, uv, level, int2(1, -1)).rgb;

    if (is_first_downsample)
    {
        // [COD] slide 168
        //
        // The first downsample pass reads from the rendered frame which may exhibit
        // 'fireflies' (individual very bright pixels) that should not cause the bloom effect.
        //
        // The first downsample uses a firefly-reduction method proposed by Brian Karis
        // which takes a weighted-average of the samples to limit their luma range to [0, 1].
        // This implementation matches the LearnOpenGL article [PBB].
        float3 group0 = (a + b + d + e) * (0.125f / 4.0f);
        float3 group1 = (b + c + e + f) * (0.125f / 4.0f);
        float3 group2 = (d + e + g + h) * (0.125f / 4.0f);
        float3 group3 = (e + f + h + i) * (0.125f / 4.0f);
        float3 group4 = (j + k + l + m) * (0.5f / 4.0f);
        group0 *= karis_average(group0);
        group1 *= karis_average(group1);
        group2 *= karis_average(group2);
        group3 *= karis_average(group3);
        group4 *= karis_average(group4);
        return group0 + group1 + group2 + group3 + group4;
    }

    float3 sample = (a + c + g + i) * 0.03125;
    sample += (b + d + f + h) * 0.0625;
    sample += (e + j + k + l + m) * 0.125;
    return sample;
}

/// [COD] slide 162
public float3 sample_input_3x3_tent(TextureRef input_texture, SamplerRef s, uint level, float2 uv)
{
    // While this is probably technically incorrect, it makes nonuniform bloom smoother, without
    // having any impact on uniform bloom, which simply evaluates to 1.0 here.
    float2 frag_size = 1.0 / float2(input_texture.GetSize(level));
    float x = frag_size.x;
    float y = frag_size.y;

    float3 a = input_texture.SampleLevel(s, float2(uv.x - x, uv.y + y), float(level)).rgb;
    float3 b = input_texture.SampleLevel(s, float2(uv.x, uv.y + y), float(level)).rgb;
    float3 c = input_texture.SampleLevel(s, float2(uv.x + x, uv.y + y), float(level)).rgb;

    float3 d = input_texture.SampleLevel(s, float2(uv.x - x, uv.y), float(level)).rgb;
    float3 e = input_texture.SampleLevel(s, float2(uv.x, uv.y), float(level)).rgb;
    float3 f = input_texture.SampleLevel(s, float2(uv.x + x, uv.y), float(level)).rgb;

    float3 g = input_texture.SampleLevel(s, float2(uv.x - x, uv.y - y), float(level)).rgb;
    float3 h = input_texture.SampleLevel(s, float2(uv.x, uv.y - y), float(level)).rgb;
    float3 i = input_texture.SampleLevel(s, float2(uv.x + x, uv.y - y), float(level)).rgb;

    float3 sample = e * 0.25;
    sample += (b + d + f + h) * 0.125;
    sample += (a + c + g + i) * 0.0625;

    return sample;
}

// Bevy's downsample_first: the picture into level 0.
[shader("compute")]
[numthreads(8, 8, 1)]
public void DownsampleBloomFirst(uint3 id : SV_DispatchThreadID)
{
    BloomPass pass = LoadBloomPass();
    StorageRef output = { pass.constants.bloom.id, pass.level };
    uint2 size = output.GetSize();
    float2 output_uv = (float2(id.xy) + 0.5) / float2(size);
    float3 sample = sample_input_13_tap(pass.constants.source, pass.constants.sampler, 0.0, output_uv, true);
    // Lower bound of 0.0001 is to avoid propagating multiplying by 0.0 through the
    // downscaling and upscaling which would result in black boxes.
    // The upper bound is to prevent NaNs.
    sample = clamp(sample, float3(0.0001), float3(3.40282347E+37));

    sample = soft_threshold(pass.constants, sample);

    if (all(id.xy < size))
        output.Store(id.xy, float4(sample, 1.0));
}

// Bevy's downsample: the level above into the level that the pass writes.
[shader("compute")]
[numthreads(8, 8, 1)]
public void DownsampleBloom(uint3 id : SV_DispatchThreadID)
{
    BloomPass pass = LoadBloomPass();
    StorageRef output = { pass.constants.bloom.id, pass.level };
    uint2 size = output.GetSize();
    float2 uv = (float2(id.xy) + 0.5) / float2(size);
    float3 sample = sample_input_13_tap(
        pass.constants.bloom, pass.constants.sampler, float(pass.level - 1u), uv, false);
    if (all(id.xy < size))
        output.Store(id.xy, float4(sample, 1.0));
}

// Bevy's upsample: the level below, blended into the level that the pass writes.
[shader("compute")]
[numthreads(8, 8, 1)]
public void UpsampleBloom(uint3 id : SV_DispatchThreadID)
{
    BloomPass pass = LoadBloomPass();
    StorageRef output = { pass.constants.bloom.id, pass.level };
    uint2 size = output.GetSize();
    float2 uv = (float2(id.xy) + 0.5) / float2(size);
    float3 sample = sample_input_3x3_tent(pass.constants.bloom, pass.constants.sampler, pass.level + 1u, uv);
    if (all(id.xy < size))
    {
        float4 destination = output.Load(id.xy);
        float3 blended = sample * pass.blend_constant + destination.rgb;
        output.Store(id.xy, float4(blended, destination.a));
    }
}
