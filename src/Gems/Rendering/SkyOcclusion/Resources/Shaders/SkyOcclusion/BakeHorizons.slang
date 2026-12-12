// The horizons of each texel of the heights of the solid surfaces from above, at the texel's own height: the tangent
// of the elevation of the highest solid surface along each of the 8 directions of the march. A point in the open reads
// them in place of a march of its own (SkyOcclusion/Occlusion.slang, which holds the march and names its source). The
// pass runs when the gem draws the heights again, not each frame.
module "SkyOcclusion/BakeHorizons";
import Core.Heap;
import Core.Pass;
import SkyOcclusion.Occlusion;

[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_bake_horizons(uint3 id : SV_DispatchThreadID)
{
    SkyOcclusionConstants constants = LoadConstants<SkyOcclusionConstants>();
    if (any(id.xy >= constants.size))
        return;

    float2 uv = (float2(id.xy) + 0.5) / float(constants.size);
    float height = constants.raw_solid_heights.Load(id.xy, 0u).r;
    float4 first;
    float4 last;
    for (uint d = 0u; d < 4u; d++)
    {
        first[d] = get_open_horizon(constants, uv, height, d);
        last[d] = get_open_horizon(constants, uv, height, d + 4u);
    }

    StorageRef horizons_first = { constants.horizons_first.id, 0u };
    StorageRef horizons_last = { constants.horizons_last.id, 0u };
    horizons_first.Store(id.xy, first);
    horizons_last.Store(id.xy, last);
}
