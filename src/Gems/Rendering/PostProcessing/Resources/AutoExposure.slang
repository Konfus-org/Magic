// Auto exposure: a port of Bevy's crates/bevy_post_process/src/auto_exposure/auto_exposure.wesl, Bevy v0.20.1,
// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// This shader computes an auto exposure value for the current frame, which is then used as an exposure correction in
// the tone mapping shader. The auto exposure value is computed in two passes:
// - The ComputeHistogram pass calculates a histogram of the luminance values in the scene.
// - The ComputeAverage pass calculates the average luminance value of the scene, taking into account the
//   low_percent and high_percent settings. These settings define the percentage of the histogram that should be
//   excluded when calculating the average. This is useful to avoid overexposure when you have a lot of shadows, or
//   underexposure when you have a lot of bright specular reflections.
// The final target_exposure is finally used to smoothly adjust the exposure value over time.
//
// Changes from the source:
// - The entries are ComputeHistogram and ComputeAverage, after the shader standards' names for passes. The settings,
//   the compensation curve's extents and the resources are one constants struct, read through the heap.
// - No metering mask: each pixel has the weight 16, which Bevy's default mask (a white image) gives. Magic has no
//   mask to give.
// - The compensation curve is a 256 by 1 texture, as Magic has no 1D textures. Its index is clamped to 255.
// - At the end of ComputeHistogram, only the first 64 threads add their bin to the global histogram. The source lets
//   all 256 threads index the 64 bins; WGSL clamps the index, so threads 64 to 255 add bin 63 again. In SPIR-V that
//   index is undefined, so the port keeps to the 64 bins.
// - ComputeAverage writes the exposure into its own buffer, which the tonemap pass reads. The source adds it to the
//   view's color_grading.exposure, and Magic's view has no color grading.
// - The time step is the frame's real time, from the constants, in place of Bevy's globals.delta_time.
// - A step ends at the target at most. The source goes past it after a long frame, by many stops after a frame of
//   seconds, so the picture is black or white until the eye adapts again.
module "PostProcessing/AutoExposure";
import Magic.Core.Heap;
import Magic.Core.Pass;

/// Constant to convert RGB to luminance, taken from Real Time Rendering, Vol 4 pg. 278, 4th edition
static const float3 RGB_TO_LUM = float3(0.2125, 0.7154, 0.0721);

// The weight of each pixel: what Bevy's metering_weight gives for its default white mask, u32(1.0 * 16.0).
static const uint METERING_WEIGHT = 16u;

// The twin of AutoExposureConstants in AutoExposureConstants.cs: Bevy's AutoExposure and CompensationCurve uniforms,
// and the resources of the two passes.
public struct AutoExposureConstants
{
    // The picture that is metered.
    public TextureRef source;
    // The 256 compensation values of the curve, 0 to 1 over its range.
    public TextureRef compensation;
    // 64 bins of 32-bit counts.
    public BufferRef histogram;
    // One float: the view's exposure in stops, which lasts across frames.
    public BufferRef exposure;
    public float min_log_lum;
    public float inv_log_lum_range;
    public float log_lum_range;
    public float low_percent;
    public float high_percent;
    public float speed_up;
    public float speed_down;
    public float exponential_transition_distance;
    // The extents of the compensation curve.
    public float curve_min_log_lum;
    public float curve_inv_log_lum_range;
    public float min_compensation;
    public float compensation_range;
    // Seconds since the last frame.
    public float delta_time_sec;
}

groupshared uint histogram_shared[64];

/// For a given color, return the histogram bin index
uint color_to_bin(AutoExposureConstants settings, float3 hdr)
{
    // Convert color to luminance
    float lum = dot(hdr, RGB_TO_LUM);

    if (lum < exp2(settings.min_log_lum))
        return 0u;

    // Calculate the log_2 luminance and express it as a value in [0.0, 1.0]
    // where 0.0 represents the minimum luminance, and 1.0 represents the max.
    float log_lum = saturate((log2(lum) - settings.min_log_lum) * settings.inv_log_lum_range);

    // Map [0, 1] to [1, 63]. The zeroth bin is handled by the epsilon check above.
    return uint(log_lum * 62.0 + 1.0);
}

// Bevy's compute_histogram.
[shader("compute")]
[numthreads(16, 16, 1)]
public void ComputeHistogram(
    uint3 global_invocation_id : SV_DispatchThreadID, uint local_invocation_index : SV_GroupIndex)
{
    AutoExposureConstants settings = LoadConstants<AutoExposureConstants>();

    // Clear the workgroup shared histogram
    if (local_invocation_index < 64u)
        histogram_shared[local_invocation_index] = 0u;

    // Wait for all workgroup threads to clear the shared histogram
    GroupMemoryBarrierWithGroupSync();

    uint2 dim = settings.source.GetSize(0u);
    if (global_invocation_id.x < dim.x && global_invocation_id.y < dim.y)
    {
        float3 col = settings.source.Load(int2(global_invocation_id.xy), 0).rgb;
        uint index = color_to_bin(settings, col);

        // Increment the shared histogram bin by the weight of the pixel
        InterlockedAdd(histogram_shared[index], METERING_WEIGHT);
    }

    // Wait for all workgroup threads to finish updating the workgroup histogram
    GroupMemoryBarrierWithGroupSync();

    // Accumulate the workgroup histogram into the global histogram.
    // Note that the global histogram was not cleared at the beginning,
    // as it will be cleared in ComputeAverage.
    if (local_invocation_index < 64u)
    {
        uint histogram_value = histogram_shared[local_invocation_index];
        settings.histogram.InterlockedAdd(local_invocation_index * 4u, histogram_value);
    }
}

// Bevy's compute_average.
[shader("compute")]
[numthreads(1, 1, 1)]
public void ComputeAverage()
{
    AutoExposureConstants settings = LoadConstants<AutoExposureConstants>();
    uint histogram_sum = 0u;

    // Calculate the cumulative histogram and clear the histogram bins.
    // Each bin in the cumulative histogram contains the sum of all bins up to that point.
    // This way we can quickly exclude the portion of lowest and highest samples as required by
    // the low_percent and high_percent settings.
    for (uint i = 0u; i < 64u; i += 1u)
    {
        histogram_sum += settings.histogram.Load<uint>(i * 4u);
        histogram_shared[i] = histogram_sum;

        // Clear the histogram bin for the next frame
        settings.histogram.Store<uint>(i * 4u, 0u);
    }

    uint first_index = uint(float(histogram_sum) * settings.low_percent);
    uint last_index = uint(float(histogram_sum) * settings.high_percent);

    uint count = 0u;
    float sum = 0.0;
    for (uint i = 1u; i < 64u; i += 1u)
    {
        // The number of pixels in the bin. The histogram values are clamped to
        // first_index and last_index to exclude the lowest and highest samples.
        uint bin_count = clamp(histogram_shared[i], first_index, last_index)
            - clamp(histogram_shared[i - 1u], first_index, last_index);

        sum += float(bin_count) * float(i);
        count += bin_count;
    }

    float avg_lum = settings.min_log_lum;

    if (count > 0u)
    {
        // The average luminance of the included histogram samples.
        avg_lum = sum / (float(count) * 63.0) * settings.log_lum_range + settings.min_log_lum;
    }

    // The position in the compensation curve texture to sample for avg_lum.
    float u = (avg_lum - settings.curve_min_log_lum) * settings.curve_inv_log_lum_range;

    // The target exposure is the negative of the average log luminance.
    // The compensation value is added to the target exposure to adjust the exposure for
    // artistic purposes.
    int texel = min(int(saturate(u) * 255.0), 255);
    float target_exposure = settings.compensation.Load(int2(texel, 0), 0).r * settings.compensation_range
        + settings.min_compensation - avg_lum;

    // Smoothly adjust the `exposure` towards the `target_exposure`
    float exposure = settings.exposure.Load<float>(0u);
    float delta = target_exposure - exposure;
    if (target_exposure > exposure)
    {
        float speed_down = settings.speed_down * settings.delta_time_sec;
        float exp_down = speed_down / settings.exponential_transition_distance;
        exposure = exposure + min(speed_down, delta * min(exp_down, 1.0));
    }
    else
    {
        float speed_up = settings.speed_up * settings.delta_time_sec;
        float exp_up = speed_up / settings.exponential_transition_distance;
        exposure = exposure + max(-speed_up, delta * min(exp_up, 1.0));
    }

    // Keep the exposure for the tonemap pass and the next frame.
    settings.exposure.Store<float>(0u, exposure);
}
