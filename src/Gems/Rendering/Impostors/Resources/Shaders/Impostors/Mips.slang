// The mip levels of a mesh's impostor atlases, one level from the level above it. The atlases are grids of views whose
// sides are powers of two, so a 2x2 box of a level is always inside one view: no level mixes two views, as NVIDIA's
// "Improved Batching via Texture Atlases" (Wloka, 2004, "Mipmapping") asks of an atlas, whose levels stop while a view
// still has texels. The draw picks the level from the size of a view on the screen (Draw.slang).
//
// The colour, the normal and depth, and the occlusion, roughness and metallic of the four texels are averaged with the
// coverage of each as its weight, so the empty texels around a view's silhouette, which the bake cleared to 0, do not
// darken it. The coverage is the plain average.
module "Impostors/Mips";
import Core.Heap;
import Core.Pass;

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
    float coverage = 0.0;
    for (uint i = 0u; i < 4u; i++)
    {
        uint2 texel = id.xy * 2u + uint2(i & 1u, i >> 1u);
        float4 a = albedo_above.Load(texel);
        color += float4(a.rgb * a.a, a.a);
        normal_depth += normal_above.Load(texel) * a.a;
        surface += orm_above.Load(texel) * a.a;
        coverage += a.a;
    }

    float weight = 1.0 / max(coverage, 1e-6);
    albedo.Store(id.xy, float4(color.rgb * weight, coverage * 0.25));
    normal.Store(id.xy, normal_depth * weight);
    orm.Store(id.xy, surface * weight);
}
