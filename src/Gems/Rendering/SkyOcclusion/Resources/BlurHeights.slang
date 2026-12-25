// The blur of the heights from above: the "7x7 Gaussian blur on the depth" of Assassin's Creed's World Ambient
// Occlusion (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and Atmospheric Effects", Ubisoft, 2014,
// slide 43). The talk gives no code; this module is written from it. Its link is in
// SkyOcclusion/Renderer.cs.
//
// - The blur runs on the heights, which are a linear function of the orthographic depth, so it is the talk's blur of
//   the depth. It is separable: a pass along x, then one along y.
// - The weights are the binomial coefficients 1, 6, 15, 20, 15, 6, 1 over 64, the 7-tap Gaussian of sigma 1.5.
// - A texel that nothing covers has the height of the bottom of the view.
// - The first pass also keeps the heights before the blur, when the constants name a map for them, which
//   SkyOcclusion/Occlusion.slang reads to know what covers a point.
// - The first pass also turns the rows over, so that row v of the heights is at world z = world_min.y + v times the
//   texel, as SkyOcclusion/Occlusion.slang reads them. The map's rows run down the view's y, which is world z.
module "SkyOcclusion/BlurHeights";
import Magic.Core.Heap;
import Magic.Core.Pass;

// The twin of BlurHeightsConstants in BlurHeightsConstants.cs.
public struct BlurHeightsConstants
{
    // The depth from above, reversed: 1 at the top of the view, 0 at its bottom.
    public TextureRef depth;
    // The heights after the pass along x, and after the pass along y, as storage images.
    public uint across;
    public uint heights;
    public uint size;
    // The world height of the top of the view, and the metres from its top to its bottom.
    public float top;
    public float depth_range;
    // The heights before the blur, as a storage image, or 0 for none.
    public uint raw;
}

static const int RADIUS = 3;
static const float WEIGHTS[7] = {
    1.0 / 64.0, 6.0 / 64.0, 15.0 / 64.0, 20.0 / 64.0, 15.0 / 64.0, 6.0 / 64.0, 1.0 / 64.0
};

float LoadHeight(BlurHeightsConstants constants, int2 texel)
{
    int2 clamped = clamp(texel, int2(0), int2(int(constants.size) - 1));
    // The rows turned over: row v of the heights is row size - 1 - v of the view.
    float depth = constants.depth.Load(uint2(clamped.x, constants.size - 1u - uint(clamped.y)), 0u).r;
    return constants.top - (1.0 - depth) * constants.depth_range;
}

[shader("compute")]
[numthreads(8, 8, 1)]
public void BlurHeightsX(uint3 id : SV_DispatchThreadID)
{
    BlurHeightsConstants constants = LoadConstants<BlurHeightsConstants>();
    if (any(id.xy >= constants.size))
        return;

    float height = 0.0;
    for (int i = -RADIUS; i <= RADIUS; i++)
    {
        height += WEIGHTS[i + RADIUS] * LoadHeight(constants, int2(id.xy) + int2(i, 0));
    }

    StorageRef across = { constants.across, 0u };
    across.Store(id.xy, float4(height, 0.0, 0.0, 0.0));
    if (constants.raw != 0u)
    {
        StorageRef raw = { constants.raw, 0u };
        raw.Store(id.xy, float4(LoadHeight(constants, int2(id.xy)), 0.0, 0.0, 0.0));
    }
}

[shader("compute")]
[numthreads(8, 8, 1)]
public void BlurHeightsY(uint3 id : SV_DispatchThreadID)
{
    BlurHeightsConstants constants = LoadConstants<BlurHeightsConstants>();
    if (any(id.xy >= constants.size))
        return;

    StorageRef across = { constants.across, 0u };
    float height = 0.0;
    for (int i = -RADIUS; i <= RADIUS; i++)
    {
        int2 texel = clamp(int2(id.xy) + int2(0, i), int2(0), int2(int(constants.size) - 1));
        height += WEIGHTS[i + RADIUS] * across.Load(uint2(texel)).r;
    }

    StorageRef heights = { constants.heights, 0u };
    heights.Store(id.xy, float4(height, 0.0, 0.0, 0.0));
}
