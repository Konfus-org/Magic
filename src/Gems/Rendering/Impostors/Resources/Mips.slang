// The mip levels of a mesh's impostor atlases, one level from the level above it. The atlases are grids of views whose
// sides are powers of two, so a 2x2 box of a level is always inside one view: no level mixes two views, as NVIDIA's
// "SDK White Paper: Improve Batching Using Texture Atlases" (WP-01387-001-v01, section on mipmapping; the paper names
// no author) asks of an atlas, whose levels stop while a view still has texels. The draw picks the level from the size
// of a view on the screen (Draw.slang).
//
// Each texel of each atlas holds its values times its coverage in the albedo's alpha: the bake writes a coverage of 1
// and clears the empty texels to 0. So a level is the plain average of the four texels of the level above, and the
// draw divides a value by the coverage (Draw.slang). The empty texels around a view's silhouette then do not darken
// it, at any level and in the filter between two texels.
module "Impostors/Mips";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Impostors.Octahedral;

// The pass header: x, y and z the heap ids of the albedo, normal and depth, and ORM atlases; w the level to write.
[shader("compute")]
[numthreads(8, 8, 1)]
public void DownsampleImpostorAtlases(uint3 id : SV_DispatchThreadID)
{
    GpuConstants header = GetPassHeader();
    StorageRef albedo_above = { header.x, header.w - 1u };
    StorageRef normal_above = { header.y, header.w - 1u };
    StorageRef orm_above = { header.z, header.w - 1u };
    StorageRef albedo = { header.x, header.w };
    StorageRef normal = { header.y, header.w };
    StorageRef orm = { header.z, header.w };
    uint2 size = albedo.GetSize();
    if (any(id.xy >= size))
        return;

    float4 color = float4(0.0);
    float4 normal_depth = float4(0.0);
    float4 surface = float4(0.0);
    for (uint i = 0u; i < 4u; i++)
    {
        uint2 texel = id.xy * 2u + uint2(i & 1u, i >> 1u);
        color += albedo_above.Load(texel);
        normal_depth += normal_above.Load(texel);
        surface += orm_above.Load(texel);
    }

    // The albedo is at gamma 2.2: its colours average as light, weighted by the coverage that they are multiplied by.
    float coverage = color.a * 0.25;
    float3 light = float3(0.0);
    for (uint i = 0u; i < 4u; i++)
    {
        float4 texel = albedo_above.Load(id.xy * 2u + uint2(i & 1u, i >> 1u));
        light += pow(texel.rgb / max(texel.a, 1e-4), ALBEDO_GAMMA) * texel.a;
    }

    float3 mean = light * 0.25 / max(coverage, 1e-4);
    albedo.Store(id.xy, float4(pow(mean, 1.0 / ALBEDO_GAMMA) * coverage, coverage));
    normal.Store(id.xy, normal_depth * 0.25);
    orm.Store(id.xy, surface * 0.25);
}
