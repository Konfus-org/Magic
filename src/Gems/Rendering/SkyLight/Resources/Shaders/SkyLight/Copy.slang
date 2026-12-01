// Copy the base mip (level 0) from a source cubemap to a destination cubemap, performing format conversion if needed
// (the destination is always rgba16float). The alpha channel is filled with 1.0.
//
// A port of crates/bevy_pbr/src/light_probe/copy.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Magic has no cube textures. The source is the SkyCube record's texture, six faces side by side as cubemap_uv reads
//   them. The destination is level 0 of the environment that the filter reads, six faces side by side in the order
//   and with the UVs of dir_to_cube_uv (ForwardRendering/EnvironmentMap.slang). So each texel of the destination loads
//   the texel of the source that holds its direction. The two layouts only flip faces and change their order, so each
//   texel's centre lands on a texel's centre, and the copy stays exact.
// - The pass header holds the heap ids: x the source, y the destination, z the texels along a face's edge.
module "SkyLight/Copy";
import Core.Heap;
import Core.Pass;
import ForwardRendering.EnvironmentMap;

[shader("compute")]
[numthreads(8, 8, 1)]
void copy(uint3 global_id : SV_DispatchThreadID)
{
    PassHeader header = GetPassHeader();
    TextureRef src_cubemap = { header.x };
    StorageRef dst_cubemap = { header.y, 0u };
    uint size = header.z;

    // Bounds check
    if (any(global_id.xy >= size))
        return;

    float3 direction = sample_cube_dir((float2(global_id.xy) + 0.5) / float(size), global_id.z);
    int2 texel = int2(cubemap_uv(direction) * float2(6u * size, size));
    float4 color = src_cubemap.Load(texel, 0);

    dst_cubemap.Store(uint2(global_id.z * size + global_id.x, global_id.y), float4(color.rgb, 1.0));
}
