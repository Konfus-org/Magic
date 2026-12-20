// The horizons of each texel of the heights of the solid surfaces from above, at the texel's own height: the tangent
// of the elevation of the highest solid surface along each of the 8 directions of the march. A point in the open reads
// them in place of a march of its own (SkyOcclusion/Occlusion.slang, which holds the march and names its source). The
// pass runs when the gem draws the heights again, not each frame. It bakes the rows from the pass header's y on, so
// that a move of an instance bakes a strip of the map in each frame, not all of it in one (Magic's own use of time
// slicing: no source is ported).
module "SkyOcclusion/BakeHorizons";
import Magic.Core.Heap;
import Magic.Core.Pass;
import SkyOcclusion.Occlusion;

[shader("compute")]
[numthreads(8, 8, 1)]
public void BakeHorizons(uint3 id : SV_DispatchThreadID)
{
    SkyOcclusionConstants constants = LoadConstants<SkyOcclusionConstants>();
    uint2 texel = uint2(id.x, id.y + GetPassHeader().y);
    if (any(texel >= constants.size))
        return;

    float2 uv = (float2(texel) + 0.5) / float(constants.size);
    float height = constants.raw_solid_heights.Load(texel, 0u).r;
    float4 first;
    float4 last;
    for (uint d = 0u; d < 4u; d++)
    {
        first[d] = get_open_horizon(constants, uv, height, d);
        last[d] = get_open_horizon(constants, uv, height, d + 4u);
    }

    StorageRef horizons_first = { constants.horizons_first.id, 0u };
    StorageRef horizons_last = { constants.horizons_last.id, 0u };
    horizons_first.Store(texel, first);
    horizons_last.Store(texel, last);
}
