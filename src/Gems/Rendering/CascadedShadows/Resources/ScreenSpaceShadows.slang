// The sun's screen-space shadow: a port of WriteScreenSpaceShadow in bend_sss_gpu.h of Bend Studio's screen-space
// shadows, the download of 2 August 2023, Apache-2.0 (THIRD-PARTY-NOTICES.md), which Days Gone shipped for its sun.
// Each wave of 64 threads marches one ray of the screen towards the sun through the depth buffer, and each thread
// writes the shadow of one pixel of it. It finds the shadows that are smaller than a texel of the sun's cascades, such
// as the shade of a row of needles on the row below it. ScreenSpaceShadows.cs gives the dispatches.
//
// Changes from the source:
// - The options that are off by default (IgnoreEdgePixels, UsePrecisionOffset, BilinearSamplingOffsetMode, UseEarlyOut
//   and the debug outputs) are left out.
// - The depth is read with a load, where the source samples it with a border.
module "CascadedShadows/ScreenSpaceShadows";
import Magic.Core.Heap;
import Magic.Core.Pass;

// The twin of WriteScreenSpaceShadowConstants in WriteScreenSpaceShadowConstants.cs.
public struct WriteScreenSpaceShadowConstants
{
    // Bend's LightCoordinate: the sun's pixel, its depth, and the direction of the rays.
    public float4 light_coordinate;
    // The prepass depth, and the shadow that the pass writes, both of the view's size.
    public TextureRef depth;
    public TextureRef output;
    public uint2 size;
}

// Bend's recommended values. The samples set the cost and the length of the shadow in pixels.
static const int WAVE_SIZE = 64;
static const int SAMPLE_COUNT = 60;
static const int HARD_SHADOW_SAMPLES = 4;
static const int FADE_OUT_SAMPLES = 8;
static const int READ_COUNT = SAMPLE_COUNT / WAVE_SIZE + 2;

// Bend's SetDefaults. The thickness of a caster and the edge threshold are parts of the depth between a sample and the
// far plane, so they hold at each distance. The contrast makes the shadow full where a sample is near the ray, as
// Bend's SetDefaults has it.
static const float SURFACE_THICKNESS = 0.005;
static const float BILINEAR_THRESHOLD = 0.02;
static const float SHADOW_CONTRAST = 4.0;

// Magic's depth is reversed: 1 at the near plane, 0 at the far plane at infinity.
static const float FAR_DEPTH_VALUE = 0.0;
static const float NEAR_DEPTH_VALUE = 1.0;

groupshared float DepthData[READ_COUNT * WAVE_SIZE];

// The depth at a pixel, or the far depth off the view: Bend's PointBorderSampler, whose border is the far depth.
float load_depth(WriteScreenSpaceShadowConstants constants, int2 pixel)
{
    if (any(pixel < 0) || any(pixel >= int2(constants.size)))
        return FAR_DEPTH_VALUE;

    return constants.depth.Load(uint2(pixel), 0u).r;
}

// Bend's ComputeWavefrontExtents: the start pixel of the thread in the wave, and the step to the pixel WAVE_SIZE
// further along the ray.
void compute_wavefront_extents(float4 light_coordinate, int2 wave_offset, int3 group_id, uint group_thread_id,
    out float2 out_delta_xy, out float2 out_pixel_xy, out float out_pixel_distance, out bool out_major_axis_x)
{
    int2 xy = group_id.yz * WAVE_SIZE + wave_offset;

    // integer light position / fractional component
    float2 light_xy = floor(light_coordinate.xy) + 0.5;
    float2 light_xy_fraction = light_coordinate.xy - light_xy;
    bool reverse_direction = light_coordinate.w > 0.0;

    int2 sign_xy = int2(sign(float2(xy)));
    bool horizontal = abs(xy.x + sign_xy.y) < abs(xy.y - sign_xy.x);

    int2 axis;
    axis.x = horizontal ? (+sign_xy.y) : 0;
    axis.y = horizontal ? 0 : (-sign_xy.x);

    // Apply wave offset
    xy = axis * group_id.x + xy;
    float2 xy_f = float2(xy);

    // For interpolation to the light center, we only really care about the larger of the two axis
    bool x_axis_major = abs(xy_f.x) > abs(xy_f.y);
    float major_axis = x_axis_major ? xy_f.x : xy_f.y;

    float major_axis_start = abs(major_axis);
    float major_axis_end = abs(major_axis) - float(WAVE_SIZE);

    float ma_light_frac = x_axis_major ? light_xy_fraction.x : light_xy_fraction.y;
    ma_light_frac = major_axis > 0 ? -ma_light_frac : ma_light_frac;

    // back in to screen direction
    float2 start_xy = xy_f + light_xy;

    // For the very inner most ring, we need to interpolate to a pixel centered UV, so the UV->pixel rounding doesn't
    // skip output pixels
    float2 end_xy = lerp(light_coordinate.xy, start_xy,
        (major_axis_end + ma_light_frac) / (major_axis_start + ma_light_frac));

    // The major axis should be a round number
    float2 xy_delta = start_xy - end_xy;

    // Inverse the read order when reverse direction is true
    float thread_step = float(group_thread_id ^ (reverse_direction ? 0u : uint(WAVE_SIZE - 1)));

    out_pixel_xy = lerp(start_xy, end_xy, thread_step / float(WAVE_SIZE));
    out_pixel_distance = major_axis_start - thread_step + ma_light_frac;
    out_delta_xy = xy_delta;
    out_major_axis_x = x_axis_major;
}

// Bend's WriteScreenSpaceShadow. The header's x is the constants, its y and z the wave offset of the dispatch.
[shader("compute")]
[numthreads(64, 1, 1)]
public void WriteScreenSpaceShadow(uint3 group_id : SV_GroupID, uint3 group_thread : SV_GroupThreadID)
{
    WriteScreenSpaceShadowConstants constants = LoadConstants<WriteScreenSpaceShadowConstants>();
    GpuConstants header = GetPassHeader();
    float4 light_coordinate = constants.light_coordinate;
    uint group_thread_id = group_thread.x;

    float2 xy_delta;
    float2 pixel_xy;
    float pixel_distance;
    bool x_axis_major;
    compute_wavefront_extents(light_coordinate, int2(asint(header.y), asint(header.z)), int3(group_id),
        group_thread_id, xy_delta, pixel_xy, pixel_distance, x_axis_major);

    // Read in the depth values
    float sampling_depth[READ_COUNT];
    float shadowing_depth[READ_COUNT];
    float depth_thickness_scale[READ_COUNT];
    float sample_distance[READ_COUNT];

    const float direction = -light_coordinate.w;
    const float z_sign = NEAR_DEPTH_VALUE > FAR_DEPTH_VALUE ? -1.0 : +1.0;

    int2 write_xy = int2(floor(pixel_xy));

    [unroll]
    for (int i = 0; i < READ_COUNT; i++)
    {
        // We sample depth twice per pixel per sample, and interpolate with an edge detect filter
        // Interpolation should only occur on the minor axis of the ray - major axis coordinates should be at pixel
        // centers
        int2 read_xy = int2(floor(pixel_xy));
        float minor_axis = x_axis_major ? pixel_xy.y : pixel_xy.x;
        float bilinear = frac(minor_axis) - 0.5;
        int bias = bilinear > 0 ? 1 : -1;
        int2 offset_xy = int2(x_axis_major ? 0 : bias, x_axis_major ? bias : 0);

        float2 depths;
        depths.x = load_depth(constants, read_xy);
        depths.y = load_depth(constants, read_xy + offset_xy);

        // Depth thresholds (bilinear/shadow thickness) are based on a fractional ratio of the difference between
        // sampled depth and the far clip depth
        depth_thickness_scale[i] = abs(FAR_DEPTH_VALUE - depths.x);

        // If depth variance is more than a specific threshold, then just use point filtering
        bool use_point_filter = abs(depths.x - depths.y) > depth_thickness_scale[i] * BILINEAR_THRESHOLD;

        // The pixel starts sampling at this depth
        sampling_depth[i] = depths.x;

        // Any sample in this wavefront is possibly interpolated towards the bilinear sample
        // So use should use a shadowing depth that is further away, based on the difference between the two samples
        float shadow_depth = depths.x + abs(depths.x - depths.y) * z_sign;

        // Shadows cast from this depth
        shadowing_depth[i] = use_point_filter ? depths.x : shadow_depth;

        // Store for later
        sample_distance[i] = pixel_distance + (WAVE_SIZE * i) * direction;

        // Iterate to the next pixel along the ray. This will be WAVE_SIZE pixels along the ray...
        pixel_xy += xy_delta * direction;
    }

    // Write the shadow depths to LDS
    [unroll]
    for (int i = 0; i < READ_COUNT; i++)
    {
        // Perspective correct the shadowing depth, in this space, all light rays are parallel
        float stored_depth = (shadowing_depth[i] - light_coordinate.z) / sample_distance[i];

        if (i != 0)
        {
            // For pixels within sampling distance of the light, it is possible that sampling will
            // overshoot the light coordinate for extended reads. We want to ignore these samples
            stored_depth = sample_distance[i] > 0 ? stored_depth : 1e10;
        }

        // Store the depth values in groupshared
        DepthData[i * WAVE_SIZE + group_thread_id] = stored_depth;
    }

    // Sync wavefronts now groupshared DepthData is written
    GroupMemoryBarrierWithGroupSync();

    // perspective correct the depth
    float start_depth = (sampling_depth[0] - light_coordinate.z) / sample_distance[0];

    // Start by reading the next value
    int sample_index = int(group_thread_id) + 1;

    float4 shadow_value = 1;
    float hard_shadow = 1;

    // This is the inverse of how large the shadowing window is for the projected sample data.
    // All values in the LDS sample list are scaled by 1.0 / sample_distance, such that all light directions become
    // parallel. The multiply by sample_distance[0] here is to compensate for the projection divide in the data.
    // The 1.0 / SURFACE_THICKNESS is to adjust user selected thickness. So a 0.5% thickness will scale depth values
    // from [0,1] to [0,200]. The shadow window is always 1 wide.
    // 1.0 / depth_thickness_scale[0] is because SURFACE_THICKNESS is percentage of remaining depth between the sample
    // and the far clip - not a percentage of the full depth range.
    // The min() function is to make sure the window is a minimum width when very close to the light. The +direction
    // term will bias the result so the pixel at the very center of the light is either fully lit or shadowed
    float depth_scale = min(sample_distance[0] + direction, 1.0 / SURFACE_THICKNESS) * sample_distance[0]
        / depth_thickness_scale[0];

    start_depth = start_depth * depth_scale - z_sign;

    // The first number of hard shadow samples, a single pixel can produce a full shadow
    [unroll]
    for (int i = 0; i < HARD_SHADOW_SAMPLES; i++)
    {
        float depth_delta = abs(start_depth - DepthData[sample_index + i] * depth_scale);

        // We want to find the distance of the sample that is closest to the reference depth
        hard_shadow = min(hard_shadow, depth_delta);
    }

    // Brute force go!
    // The main shadow samples, averaged in to a set of 4 shadow values
    [unroll]
    for (int i = HARD_SHADOW_SAMPLES; i < SAMPLE_COUNT - FADE_OUT_SAMPLES; i++)
    {
        float depth_delta = abs(start_depth - DepthData[sample_index + i] * depth_scale);

        // Do the same as the hard_shadow code above, but this will accumulate to 4 separate values.
        // By using 4 values, the average shadow can be taken, which can help soften single-pixel shadows.
        shadow_value[i & 3] = min(shadow_value[i & 3], depth_delta);
    }

    // Final fade out samples
    [unroll]
    for (int i = SAMPLE_COUNT - FADE_OUT_SAMPLES; i < SAMPLE_COUNT; i++)
    {
        float depth_delta = abs(start_depth - DepthData[sample_index + i] * depth_scale);

        // Add the fade value to these samples
        const float fade_out = float(i + 1 - (SAMPLE_COUNT - FADE_OUT_SAMPLES)) / float(FADE_OUT_SAMPLES + 1) * 0.75;

        shadow_value[i & 3] = min(shadow_value[i & 3], depth_delta + fade_out);
    }

    // Apply the contrast value.
    // A value of 0 indicates a sample was exactly matched to the reference depth (and the result is fully shadowed)
    // We want some boost to this range, so samples don't have to exactly match to produce a full shadow.
    shadow_value = saturate(shadow_value * SHADOW_CONTRAST + (1 - SHADOW_CONTRAST));
    hard_shadow = saturate(hard_shadow * SHADOW_CONTRAST + (1 - SHADOW_CONTRAST));

    // Take the average of 4 samples, this is useful to reduces aliasing noise in the source depth, especially with
    // long shadows.
    float result = dot(shadow_value, 0.25);

    // If the first samples are always producing a hard shadow, then compute this value separately.
    result = min(hard_shadow, result);

    // A wave near the edge reaches past the view, where Vulkan gives a write no meaning.
    if (all(write_xy >= 0) && all(write_xy < int2(constants.size)))
    {
        StorageRef output = { constants.output.id, 0u };
        output.Store(uint2(write_xy), float4(result));
    }
}
