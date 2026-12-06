// The noise that more than one pass reads. Both functions are ports of crates/bevy_pbr/src/render/utils.wesl of Bevy
// (https://github.com/bevyengine/bevy), v0.20.1, MIT or Apache-2.0, used under MIT; their sources are named on each.
module "Core/Noise";

// Jorge Jimenez's interleaved gradient noise ("Next Generation Post Processing in Call of Duty: Advanced Warfare",
// SIGGRAPH 2014), with the offset of each of 64 frames that Bevy's interleaved_gradient_noise adds: a value from 0 to 1
// for each pixel that changes with the frame.
public float GetInterleavedGradientNoise(float2 pixel, uint frame)
{
    float2 xy = pixel + 5.588238 * float(frame % 64u);
    return frac(52.9829189 * frac(0.06711056 * xy.x + 0.00583715 * xy.y));
}

// Bevy's rand_f: a white-noise value from 0 to 1 from the PCG hash (https://www.pcg-random.org,
// https://www.reedbeta.com/blog/hash-functions-for-gpu-rendering), which moves state on.
public float GetRandomFloat(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float((word >> 22u) ^ word) * asfloat(0x2f800004u);
}

// Bevy's rand_vec2f: two values of GetRandomFloat, x first.
public float2 GetRandomFloat2(inout uint state)
{
    float x = GetRandomFloat(state);
    float y = GetRandomFloat(state);
    return float2(x, y);
}
