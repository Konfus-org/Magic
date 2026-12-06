// Bevy's temporal anti-aliasing resolve.
//
// Source: Bevy v0.20.1, crates/bevy_anti_alias/src/taa/taa.wesl (tag commit a0577b5c6a7b208719dd761c5c6a7a539e472a97).
// Licence: MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md at the root of this gem). The three functions
// RGB_to_YCoCg, YCoCg_to_RGB and clip_towards_aabb_center are Playdead's (MIT), as the source says.
//
// Changes from the source:
// - The pass is a compute pass with one thread for each pixel, not a full-screen fragment pass. Magic records compute
//   passes with no full-screen triangle. The uv is the centre of the thread's pixel, as the fragment's uv is. A thread
//   outside the picture returns, because whole groups cover the picture.
// - textureSample is SampleLevel at level 0. The textures have one level, so the result is the same, and a compute
//   pass has no derivatives.
// - The two colour targets (view_target and history) are storage images that the pass writes.
// - The textures and samplers come from the bindless heap, through the pass's TaaConstants.
// - TONEMAP is always on. Bevy sets it for an HDR camera, and Magic's lit picture is always HDR.
// - RESET is a branch on TaaConstants.reset, not a shader def. The shader standards ask for few variants, and the
//   value is the same for the whole pass.
// - The depth texture is read as the red channel of a float texture: the heap has no depth texture type.
// - The reversible tonemap weighs by luminance, c / (1 + luma), as Karis' "High Quality Temporal Supersampling"
//   (SIGGRAPH 2014, slide 20) does, which the source cites, not by the largest channel as AMD's resolve tonemapper.
//   The largest channel of a mix of two hues is smaller than that of either, so the inverse made the edge between a
//   blue sky and a yellow-green slope darker than both. A mix of luma-weighted colours keeps its luminance between
//   theirs. YCoCg_to_RGB therefore keeps channels above 1, which a saturated colour can have after the weight.
// - With TaaConstants.counts_history, the confidence is the count of the frames in the history, and the lit picture
//   blends in as one part of that count: historyLength and alpha = max(gAlpha, 1.0 / historyLength) of Falcor's SVGF
//   pass (Source/RenderPasses/SVGFPass/SVGFReproject.ps.slang, commit 95b516307065216b67aa6700c27e3777b3ad3811,
//   BSD 3-Clause). The source adds 10 for each still frame, so a pixel that came into view keeps about 0.8 of its
//   first frame after 5 more. Magic's lit picture holds noise that turns each frame, which that first frame shows.
// - The pass upscales, as Filament's TAA does with its upscaling option (filament/src/materials/antiAliasing/taa/
//   taa.mat, branch main, Apache-2.0). The history and the targets have the output's size, and view_target is
//   smaller. From Filament: the pixel of view_target that an output pixel reads, the Lanczos-2 weights of its 3 by 3
//   neighbours for the jitter, the clamp of the result to the neighbours, the confidence that scales the blend, and
//   the variance box made wider by the scale. With a scale of 1 the resolve is the source's.
module "TemporalAntiAliasing/Taa";

import Core.Heap;
import Core.Pass;

// References:
// https://www.elopezr.com/temporal-aa-and-the-quest-for-the-holy-trail
// http://behindthepixels.io/assets/files/TemporalAA.pdf
// http://leiy.cc/publications/TAA/TAA_EG2020_Talk.pdf
// https://advances.realtimerendering.com/s2014/index.html#_HIGH-QUALITY_TEMPORAL_SUPERSAMPLING

/// Controls how much to blend between the current and past samples
/// Lower numbers = less of the current sample and more of the past sample = more smoothing
/// Values chosen empirically
static const float DEFAULT_HISTORY_BLEND_RATE = 0.1; // Default blend rate to use when no confidence in history
static const float MIN_HISTORY_BLEND_RATE = 0.015; // Minimum blend rate allowed, to ensure at least some of the current sample is used

// What the pass reads and writes: the bindings of the source, with the two targets and the reset. C#'s TaaConstants.
public struct TaaConstants
{
    public TextureRef view_target;
    public TextureRef history;
    public TextureRef motion_vectors;
    public TextureRef depth;
    public SamplerRef nearest_sampler;
    public SamplerRef linear_sampler;
    // The target that the source's Output.view_target goes to.
    public uint out_view_target;
    // The target that the source's Output.history goes to.
    public uint out_history;
    // 1 when the view has no history: the source's RESET.
    public uint reset;
    // 1 when the confidence counts the history's frames (TemporalAntiAliasing.IsHistoryCounted), 0 for the source's.
    public uint counts_history;
    // The offset of this frame's projection, in pixels of view_target: Filament's jitter.
    public float2 jitter;
    // The size of the targets over the size of view_target, 1 or more: Filament's scale.
    public float scale;
}

struct Output
{
    float4 view_target;
    float4 history;
}

// TAA is ideally applied after tonemapping, but before post processing
// Post processing wants to go before tonemapping, which conflicts
// Solution: Put TAA before tonemapping, tonemap TAA input, apply TAA, invert-tonemap TAA output
// https://advances.realtimerendering.com/s2014/index.html#_HIGH-QUALITY_TEMPORAL_SUPERSAMPLING, slide 20
// https://gpuopen.com/learn/optimized-reversible-tonemapper-for-resolve
float rcp(float x) { return 1.0 / x; }
float max3(float3 x) { return max(x.r, max(x.g, x.b)); }
float luma(float3 x) { return dot(x, float3(0.2126, 0.7152, 0.0722)); }
float3 tonemap(float3 color) { return color * rcp(luma(color) + 1.0); }
// A colour that the AABB clip moved to a corner can have a weighted luminance of 1 or more, which no colour maps to:
// it takes the largest value that a half float holds.
float3 reverse_tonemap(float3 color) { return color * rcp(max(1.0 - luma(color), 1.0 / 65504.0)); }

// The following 3 functions are from Playdead (MIT-licensed)
// https://github.com/playdeadgames/temporal/blob/master/Assets/Shaders/TemporalReprojection.shader
float3 RGB_to_YCoCg(float3 rgb)
{
    let y = (rgb.r / 4.0) + (rgb.g / 2.0) + (rgb.b / 4.0);
    let co = (rgb.r / 2.0) - (rgb.b / 2.0);
    let cg = (-rgb.r / 4.0) + (rgb.g / 2.0) - (rgb.b / 4.0);
    return float3(y, co, cg);
}

float3 YCoCg_to_RGB(float3 ycocg)
{
    let r = ycocg.x + ycocg.y - ycocg.z;
    let g = ycocg.x + ycocg.z;
    let b = ycocg.x - ycocg.y - ycocg.z;
    return max(float3(r, g, b), 0.0);
}

float3 clip_towards_aabb_center(float3 history_color, float3 current_color, float3 aabb_min, float3 aabb_max)
{
    let p_clip = 0.5 * (aabb_max + aabb_min);
    let e_clip = 0.5 * (aabb_max - aabb_min) + 0.00000001;
    let v_clip = history_color - p_clip;
    let v_unit = v_clip / e_clip;
    let a_unit = abs(v_unit);
    let ma_unit = max3(a_unit);
    if (ma_unit > 1.0)
    {
        return p_clip + (v_clip / ma_unit);
    }
    else
    {
        return history_color;
    }
}

// Filament's lanczos2 (filament/src/materials/antiAliasing/taa/taa.mat, Apache-2.0): an approximation of the
// Lanczos-2 kernel as a polynomial, for x from -2 to 2.
static const float LANCZOS_T = -0.354377;
float lanczos2(float x)
{
    let x2 = x * x;
    let a = x2 - 4.0;
    return -(a * a) * (x2 - 1.0) * (LANCZOS_T * x2 + 1.0) / 16.0;
}

float3 lanczos2(float3 x)
{
    return float3(lanczos2(x.x), lanczos2(x.y), lanczos2(x.z));
}

float3 sample_history(TaaConstants bindings, float u, float v)
{
    return bindings.history.SampleLevel(bindings.linear_sampler, float2(u, v), 0.0).rgb;
}

float3 sample_view_target(TaaConstants bindings, float2 uv)
{
    var sample = bindings.view_target.SampleLevel(bindings.nearest_sampler, uv, 0.0).rgb;
    sample = tonemap(sample);
    return RGB_to_YCoCg(sample);
}

Output resolve(TaaConstants bindings, float2 uv)
{
    // Magic: the history and the targets have the output's size. view_target, the depth and the motion vectors have
    // the size that the world draws at, which is smaller when the pass upscales.
    let input_size = float2(bindings.view_target.GetSize(0u));
    let texel_size = 1.0 / input_size;
    let texture_size = float2(bindings.history.GetSize(0u));
    let is_upscaling = bindings.scale > 1.0;

    // Filament's upscaling: the pixel of view_target that holds this pixel of the output. It does not change with
    // the jitter, so the 3 by 3 neighbours do not jump from frame to frame.
    let input_position = uv * input_size;
    let closest_position = floor(input_position) + 0.5;
    let input_uv = is_upscaling ? closest_position * texel_size : uv;

    // Fetch the current sample
    let original_color = bindings.view_target.SampleLevel(bindings.nearest_sampler, input_uv, 0.0);
    var current_color = original_color.rgb;
    current_color = tonemap(current_color);

    // The 3 by 3 neighbours, for the variance clipping and for the upscale.
    let s_tl = sample_view_target(bindings, input_uv + float2(-texel_size.x, texel_size.y));
    let s_tm = sample_view_target(bindings, input_uv + float2(0.0, texel_size.y));
    let s_tr = sample_view_target(bindings, input_uv + float2(texel_size.x, texel_size.y));
    let s_ml = sample_view_target(bindings, input_uv + float2(-texel_size.x, 0.0));
    let s_mm = RGB_to_YCoCg(current_color);
    let s_mr = sample_view_target(bindings, input_uv + float2(texel_size.x, 0.0));
    let s_bl = sample_view_target(bindings, input_uv + float2(-texel_size.x, -texel_size.y));
    let s_bm = sample_view_target(bindings, input_uv + float2(0.0, -texel_size.y));
    let s_br = sample_view_target(bindings, input_uv + float2(texel_size.x, -texel_size.y));

    // Filament's reconstruction of the current sample when it upscales: the 3 by 3 neighbours, each with the
    // Lanczos-2 weight of its distance from this pixel of the output, in pixels of the output. The jitter moved the
    // picture, so the centre of a pixel of view_target shows the point that is the jitter before it. The sum of the
    // weights is the confidence in the sample: it is small when no neighbour is near the pixel.
    var confidence = 1.0;
    [branch]
    if (is_upscaling)
    {
        let d = closest_position - bindings.jitter - input_position;
        let wx = lanczos2(clamp((d.x + float3(-1.0, 0.0, 1.0)) * bindings.scale, -2.0, 2.0));
        let wy = lanczos2(clamp((d.y + float3(-1.0, 0.0, 1.0)) * bindings.scale, -2.0, 2.0));
        let sum = (wx.x + wx.y + wx.z) * (wy.x + wy.y + wy.z);
        var filtered = (s_bl * wx.x + s_bm * wx.y + s_br * wx.z) * wy.x;
        filtered += (s_ml * wx.x + s_mm * wx.y + s_mr * wx.z) * wy.y;
        filtered += (s_tl * wx.x + s_tm * wx.y + s_tr * wx.z) * wy.z;
        filtered = abs(sum) > 0.1 ? filtered / sum : s_mm;

        // Clamp to the neighbours in RGB, against the ringing of the kernel.
        let c_tl = YCoCg_to_RGB(s_tl);
        let c_tm = YCoCg_to_RGB(s_tm);
        let c_tr = YCoCg_to_RGB(s_tr);
        let c_ml = YCoCg_to_RGB(s_ml);
        let c_mr = YCoCg_to_RGB(s_mr);
        let c_bl = YCoCg_to_RGB(s_bl);
        let c_bm = YCoCg_to_RGB(s_bm);
        let c_br = YCoCg_to_RGB(s_br);
        let box_min = min(min(min(c_tl, c_tm), min(c_tr, c_ml)), min(min(current_color, c_mr), min(c_bl, min(c_bm, c_br))));
        let box_max = max(max(max(c_tl, c_tm), max(c_tr, c_ml)), max(max(current_color, c_mr), max(c_bl, max(c_bm, c_br))));
        current_color = clamp(YCoCg_to_RGB(filtered), box_min, box_max);
        confidence = saturate(sum);
    }

    var history_confidence: float;
    [branch]
    if (bindings.reset == 0u)
    {
        // Pick the closest motion_vector from 5 samples (reduces aliasing on the edges of moving entities)
        // https://advances.realtimerendering.com/s2014/index.html#_HIGH-QUALITY_TEMPORAL_SUPERSAMPLING, slide 27
        let offset = texel_size * 2.0;
        let d_uv_tl = uv + float2(-offset.x, offset.y);
        let d_uv_tr = uv + float2(offset.x, offset.y);
        let d_uv_bl = uv + float2(-offset.x, -offset.y);
        let d_uv_br = uv + float2(offset.x, -offset.y);
        var closest_uv = uv;
        let d_tl = bindings.depth.SampleLevel(bindings.nearest_sampler, d_uv_tl, 0.0).r;
        let d_tr = bindings.depth.SampleLevel(bindings.nearest_sampler, d_uv_tr, 0.0).r;
        var closest_depth = bindings.depth.SampleLevel(bindings.nearest_sampler, uv, 0.0).r;
        let d_bl = bindings.depth.SampleLevel(bindings.nearest_sampler, d_uv_bl, 0.0).r;
        let d_br = bindings.depth.SampleLevel(bindings.nearest_sampler, d_uv_br, 0.0).r;
        if (d_tl > closest_depth)
        {
            closest_uv = d_uv_tl;
            closest_depth = d_tl;
        }
        if (d_tr > closest_depth)
        {
            closest_uv = d_uv_tr;
            closest_depth = d_tr;
        }
        if (d_bl > closest_depth)
        {
            closest_uv = d_uv_bl;
            closest_depth = d_bl;
        }
        if (d_br > closest_depth)
        {
            closest_uv = d_uv_br;
        }
        let closest_motion_vector = bindings.motion_vectors.SampleLevel(bindings.nearest_sampler, closest_uv, 0.0).rg;

        // Reproject to find the equivalent sample from the past
        // Uses 5-sample Catmull-Rom filtering (reduces blurriness)
        // Catmull-Rom filtering: https://gist.github.com/TheRealMJP/c83b8c0f46b63f3a88a5986f4fa982b1
        // Ignoring corners: https://www.activision.com/cdn/research/Dynamic_Temporal_Antialiasing_and_Upsampling_in_Call_of_Duty_v4.pdf#page=68
        // Technically we should renormalize the weights since we're skipping the corners, but it's basically the same result
        let history_uv = uv - closest_motion_vector;
        let sample_position = history_uv * texture_size;
        let texel_center = floor(sample_position - 0.5) + 0.5;
        let f = sample_position - texel_center;
        let w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
        let w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
        let w2 = f * (0.5 + f * (2.0 - 1.5 * f));
        let w3 = f * f * (-0.5 + 0.5 * f);
        let w12 = w1 + w2;
        let history_texel_size = 1.0 / texture_size;
        let texel_position_0 = (texel_center - 1.0) * history_texel_size;
        let texel_position_3 = (texel_center + 2.0) * history_texel_size;
        let texel_position_12 = (texel_center + (w2 / w12)) * history_texel_size;
        var history_color = sample_history(bindings, texel_position_12.x, texel_position_0.y) * w12.x * w0.y;
        history_color += sample_history(bindings, texel_position_0.x, texel_position_12.y) * w0.x * w12.y;
        history_color += sample_history(bindings, texel_position_12.x, texel_position_12.y) * w12.x * w12.y;
        history_color += sample_history(bindings, texel_position_3.x, texel_position_12.y) * w3.x * w12.y;
        history_color += sample_history(bindings, texel_position_12.x, texel_position_3.y) * w12.x * w3.y;

        // Constrain past sample with 3x3 YCoCg variance clipping (reduces ghosting)
        // YCoCg: https://advances.realtimerendering.com/s2014/index.html#_HIGH-QUALITY_TEMPORAL_SUPERSAMPLING, slide 33
        // Variance clipping: https://developer.download.nvidia.com/gameworks/events/GDC2016/msalvi_temporal_supersampling.pdf
        let moment_1 = s_tl + s_tm + s_tr + s_ml + s_mm + s_mr + s_bl + s_bm + s_br;
        let moment_2 = (s_tl * s_tl) + (s_tm * s_tm) + (s_tr * s_tr) + (s_ml * s_ml) + (s_mm * s_mm) + (s_mr * s_mr) + (s_bl * s_bl) + (s_bm * s_bm) + (s_br * s_br);
        let mean = moment_1 / 9.0;
        let variance = (moment_2 / 9.0) - (mean * mean);
        // Filament makes the box wider by the scale when it upscales, as it makes the kernel wider.
        let std_deviation = sqrt(max(variance, float3(0.0))) * bindings.scale;
        history_color = RGB_to_YCoCg(history_color);
        history_color = clip_towards_aabb_center(history_color, s_mm, mean - std_deviation, mean + std_deviation);
        history_color = YCoCg_to_RGB(history_color);

        // How confident we are that the history is representative of the current frame
        let pixel_motion_vector = abs(closest_motion_vector) * texture_size;
        let is_still = pixel_motion_vector.x < 0.01 && pixel_motion_vector.y < 0.01;
        var current_color_factor: float;
        [branch]
        if (bindings.counts_history != 0u)
        {
            // The confidence is the count of the frames in the history, read where the surface was. A moving pixel
            // counts no further than the frames that the default rate holds, so it blends at that rate at least.
            history_confidence = bindings.history.SampleLevel(bindings.nearest_sampler, history_uv, 0.0).a + 1.0;
            if (!is_still)
            {
                history_confidence = min(history_confidence, 1.0 / DEFAULT_HISTORY_BLEND_RATE);
            }

            // The mean of the frames so far: https://hhoppe.com/supersample.pdf, section 4.1
            current_color_factor = max(1.0 / history_confidence, MIN_HISTORY_BLEND_RATE);
        }
        else
        {
            history_confidence = bindings.history.SampleLevel(bindings.nearest_sampler, uv, 0.0).a;
            if (is_still)
            {
                // Increment when pixels are not moving
                history_confidence += 10.0;
            }
            else
            {
                // Else reset
                history_confidence = 1.0;
            }

            // Blend current and past sample
            // Use more of the history if we're confident in it (reduces noise when there is no motion)
            // https://hhoppe.com/supersample.pdf, section 4.1
            current_color_factor = clamp(1.0 / history_confidence, MIN_HISTORY_BLEND_RATE, DEFAULT_HISTORY_BLEND_RATE);
        }

        // Filament's alpha: less of a current sample that is far from the pixel.
        current_color_factor *= confidence;

        // Reject history when motion vectors point off screen
        if (any(saturate(history_uv) != history_uv))
        {
            current_color_factor = 1.0;
            history_confidence = 1.0;
        }

        current_color = lerp(history_color, current_color, current_color_factor);
    }
    else
    {
        // A counted history starts at the one frame that it holds.
        history_confidence = bindings.counts_history != 0u ? 1.0 : 1.0 / MIN_HISTORY_BLEND_RATE;
    }

    // Write output to history and view target
    Output out;
    out.history = float4(current_color, history_confidence);
    current_color = reverse_tonemap(current_color);
    out.view_target = float4(current_color, original_color.a);
    return out;
}

// Bevy's fragment entry taa, as a compute pass: resolves one pixel into the view's target and its history.
[shader("compute")]
[numthreads(8, 8, 1)]
void taa(uint3 thread : SV_DispatchThreadID)
{
    TaaConstants bindings = LoadConstants<TaaConstants>();
    uint2 size = bindings.history.GetSize(0u);
    if (any(thread.xy >= size))
        return;

    let uv = (float2(thread.xy) + 0.5) / float2(size);
    Output out = resolve(bindings, uv);
    StorageRef view_target = { bindings.out_view_target, 0u };
    StorageRef history = { bindings.out_history, 0u };
    view_target.Store(thread.xy, out.view_target);
    history.Store(thread.xy, out.history);
}
