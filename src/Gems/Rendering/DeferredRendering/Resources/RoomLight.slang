// The room light: the mean light of the lit picture of a view, in nits, of its top half and of its bottom half. The
// room light fill of the next frame reflects it where the sky is hidden (PbrFunctions.slang), so a smooth surface
// shows the colour and the brightness of what the view shows: the top half above the horizon, the bottom half below.
module "DeferredRendering/RoomLight";
import Magic.Core.Heap;
import Magic.Core.Pass;

// The twin of MeasureRoomLightConstants in RoomLight.cs.
struct MeasureRoomLightConstants
{
    TextureRef source;
    uint room;
    float nits_per_unit;
}

// The threads of the group, each over SAMPLES by SAMPLES texels of its cell of the picture.
static const uint GROUP_SIZE = 16u;
static const uint SAMPLES = 4u;
static const uint HALF_CELLS = GROUP_SIZE * GROUP_SIZE / 2u;

groupshared float3 g_sums[GROUP_SIZE * GROUP_SIZE];

// The texel of the picture of sample (x, y) of the lane's cell.
float3 LoadSample(MeasureRoomLightConstants constants, uint2 lane, uint x, uint y, float2 size)
{
    float2 at = (float2(lane * SAMPLES + uint2(x, y)) + 0.5) / float(GROUP_SIZE * SAMPLES);
    return max(constants.source.Load(uint2(at * size), 0u).rgb, float3(0.0));
}

// The sum of the cells of the half of thread `index`, 0 the top and 1 the bottom.
float3 GetHalfSum(uint index)
{
    float3 sum = float3(0.0);
    for (uint cell = 0u; cell < HALF_CELLS; cell++)
    {
        sum += g_sums[index * HALF_CELLS + cell];
    }
    return sum;
}

// One group. Each thread sums the light of its cell. Then the mean of the light of each half goes into texel 0 (the
// top half) and texel 1 (the bottom half) of the room light.
[shader("compute")]
[numthreads(GROUP_SIZE, GROUP_SIZE, 1)]
public void MeasureRoomLight(uint3 lane : SV_GroupThreadID, uint index : SV_GroupIndex)
{
    MeasureRoomLightConstants constants = LoadConstants<MeasureRoomLightConstants>();
    float2 size = float2(constants.source.GetSize(0u));
    float3 sum = float3(0.0);
    for (uint y = 0u; y < SAMPLES; y++)
    {
        for (uint x = 0u; x < SAMPLES; x++)
        {
            sum += LoadSample(constants, lane.xy, x, y, size);
        }
    }

    g_sums[index] = sum;
    GroupMemoryBarrierWithGroupSync();
    if (index >= 2u)
        return;

    StorageRef room = { constants.room, 0u };
    float3 light = GetHalfSum(index) / float(HALF_CELLS * SAMPLES * SAMPLES) * constants.nits_per_unit;
    room.Store(uint2(index, 0u), float4(light, 1.0));
}
