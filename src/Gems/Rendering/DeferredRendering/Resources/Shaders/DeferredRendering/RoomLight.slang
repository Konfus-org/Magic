// The room light: the mean light of the lit picture of a view, in nits, of its top half and of its bottom half. The
// room light fill of the next frame reflects it where the sky is hidden (PbrFunctions.slang), so a smooth surface
// shows the colour and the brightness of what the view shows: the top half above the horizon, the bottom half below.
module "DeferredRendering/RoomLight";
import Core.Heap;
import Core.Math;
import Core.Pass;

// The twin of RoomLightConstants in RoomLight.cs.
struct RoomLightConstants
{
    TextureRef picture;
    uint room;
    float nits_per_unit;
    // The part of the new mean that a frame takes: 1 when the room light is new, else a little, so the light follows
    // the view smoothly.
    float blend;
}

// The most that a texel of the picture adds, as a part of the geometric mean of the light of its half: a small bright
// point, such as a lamp or the sun's disc, does not light the whole room.
static const float MAX_OVER_MEAN = 4.0;

// The threads of the group, each over SAMPLES by SAMPLES texels of its cell of the picture.
static const uint GROUP_SIZE = 16u;
static const uint SAMPLES = 4u;
static const uint HALF_CELLS = GROUP_SIZE * GROUP_SIZE / 2u;

groupshared float3 g_sums[GROUP_SIZE * GROUP_SIZE];
groupshared float g_limits[2];

// The texel of the picture of sample (x, y) of the thread's cell.
float3 load_sample(RoomLightConstants constants, uint2 thread, uint x, uint y, float2 size)
{
    float2 at = (float2(thread * SAMPLES + uint2(x, y)) + 0.5) / float(GROUP_SIZE * SAMPLES);
    return max(constants.picture.Load(uint2(at * size), 0u).rgb, float3(0.0));
}

// Adds the sums of the cells of the half of thread `index`, 0 the top and 1 the bottom.
float3 sum_half(uint index)
{
    float3 sum = float3(0.0);
    for (uint cell = 0u; cell < HALF_CELLS; cell++)
    {
        sum += g_sums[index * HALF_CELLS + cell];
    }
    return sum;
}

// One group. First the geometric mean of the luminance of each half, which a few bright texels do not move; then the
// mean of the light of each half, with each texel at most MAX_OVER_MEAN times that, into texel 0 (the top half) and
// texel 1 (the bottom half) of the room light.
[shader("compute")]
[numthreads(GROUP_SIZE, GROUP_SIZE, 1)]
public void MeasureRoomLight(uint3 thread : SV_GroupThreadID, uint index : SV_GroupIndex)
{
    RoomLightConstants constants = LoadConstants<RoomLightConstants>();
    float2 size = float2(constants.picture.GetSize(0u));
    float logs = 0.0;
    for (uint y = 0u; y < SAMPLES; y++)
    {
        for (uint x = 0u; x < SAMPLES; x++)
        {
            logs += log2(GetLuminance(load_sample(constants, thread.xy, x, y, size)) + 1e-6);
        }
    }

    g_sums[index] = float3(logs, 0.0, 0.0);
    GroupMemoryBarrierWithGroupSync();
    if (index < 2u)
        g_limits[index] = MAX_OVER_MEAN * exp2(sum_half(index).x / float(HALF_CELLS * SAMPLES * SAMPLES));

    GroupMemoryBarrierWithGroupSync();
    float limit = g_limits[thread.y < GROUP_SIZE / 2u ? 0u : 1u];
    float3 sum = float3(0.0);
    for (uint y = 0u; y < SAMPLES; y++)
    {
        for (uint x = 0u; x < SAMPLES; x++)
        {
            float3 light = load_sample(constants, thread.xy, x, y, size);
            sum += light * min(1.0, limit / max(GetLuminance(light), 1e-6));
        }
    }

    g_sums[index] = sum;
    GroupMemoryBarrierWithGroupSync();
    if (index >= 2u)
        return;

    StorageRef room = { constants.room, 0u };
    float3 light = sum_half(index) / float(HALF_CELLS * SAMPLES * SAMPLES) * constants.nits_per_unit;
    // A new room light holds no number yet, so it takes the mean alone.
    if (constants.blend < 1.0)
        light = lerp(room.Load(uint2(index, 0u)).rgb, light, constants.blend);

    room.Store(uint2(index, 0u), float4(light, 1.0));
}
