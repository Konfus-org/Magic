// Single pass downsampling shader for creating the mip chain for a texture
// Ported from https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/c16b1d286b5b438b75da159ab51ff426bacea3d1/sdk/include/FidelityFX/gpu/spd/ffx_spd.h
//
// A port of crates/bevy_core_pipeline/src/mip_generation/downsample.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under
// MIT, with SpdReduceLoadSourceImage4 of ffx_spd.h, FidelityFX SPD as FSR 2.2 ships it (FidelityFX-FSR2 commit
// 1680d1ed, src/ffx-fsr2-api/shaders/ffx_spd.h), MIT (THIRD-PARTY-NOTICES.md). It is the variant that generate.rs of
// Bevy specialises for an environment map: ARRAY_TEXTURE, Rgba16Float, and the two passes of SPLIT_BIND_GROUP_FIRST
// and SPLIT_BIND_GROUP_SECOND.
//
// Changes from the source:
// - Magic has no texture arrays. The six faces of the environment lie side by side in one 2D texture, and each level
//   halves them, so face `slice` of level m starts at texel slice * (face_size >> m). spd_store writes no texel past
//   its face's edge, which in an array is past the layer and dropped, and here would be in the next face. The loads
//   clamp to the face: what a load past the face's edge gives only goes into a texel that is not stored.
// - Each level is a storage view from the heap, where Bevy binds one view for each level. The source level 0 and
//   level 6 are loaded through their storage views, as in Bevy's COMBINE_BIND_GROUP variant.
// - spd_reduce_load_source_image averages the four texels of level 0, as ffx_spd.h's SpdReduceLoadSourceImage4 does.
//   Bevy samples the source with a linear sampler at the centre of the first of the four texels, which reads that texel
//   alone.
// - Only the path without SUBGROUP_SUPPORT is ported: it does not depend on the size of a wave.
// - The pass header holds Bevy's constants: x the heap id of the texture, y mips (the levels after level 0), and z the
//   texels along a face's edge in level 0, in place of inverse_input_size.
module "SkyLight/Downsample";
import Core.Heap;
import Core.Pass;

struct Constants
{
    uint texture;
    uint mips;
    uint face_size;
}

Constants get_constants()
{
    PassHeader header = GetPassHeader();
    Constants constants;
    constants.texture = header.x;
    constants.mips = header.y;
    constants.face_size = header.z;
    return constants;
}

groupshared float spd_intermediate_r[16][16];
groupshared float spd_intermediate_g[16][16];
groupshared float spd_intermediate_b[16][16];
groupshared float spd_intermediate_a[16][16];

[shader("compute")]
[numthreads(256, 1, 1)]
void downsample_first(uint3 workgroup_id : SV_GroupID, uint local_invocation_index : SV_GroupIndex)
{
    uint2 sub_xy = remap_for_wave_reduction(local_invocation_index % 64u);
    uint x = sub_xy.x + 8u * ((local_invocation_index >> 6u) % 2u);
    uint y = sub_xy.y + 8u * (local_invocation_index >> 7u);

    Constants constants = get_constants();
    spd_downsample_mips_0_1(x, y, workgroup_id.xy, local_invocation_index, constants.mips, workgroup_id.z);

    spd_downsample_next_four(x, y, workgroup_id.xy, local_invocation_index, 2u, constants.mips, workgroup_id.z);
}

// TODO: Once wgpu supports globallycoherent buffers, make it actually a single pass
[shader("compute")]
[numthreads(256, 1, 1)]
void downsample_second(uint3 workgroup_id : SV_GroupID, uint local_invocation_index : SV_GroupIndex)
{
    uint2 sub_xy = remap_for_wave_reduction(local_invocation_index % 64u);
    uint x = sub_xy.x + 8u * ((local_invocation_index >> 6u) % 2u);
    uint y = sub_xy.y + 8u * (local_invocation_index >> 7u);

    Constants constants = get_constants();
    spd_downsample_mips_6_7(x, y, constants.mips, workgroup_id.z);

    spd_downsample_next_four(x, y, uint2(0u), local_invocation_index, 8u, constants.mips, workgroup_id.z);
}

void spd_downsample_mips_0_1(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint mips, uint slice)
{
    float4 v[4];

    uint2 tex = (workgroup_id * 64u) + uint2(x * 2u, y * 2u);
    uint2 pix = (workgroup_id * 32u) + uint2(x, y);
    v[0] = spd_reduce_load_source_image(tex, slice);
    spd_store(pix, v[0], 0u, slice);

    tex = (workgroup_id * 64u) + uint2(x * 2u + 32u, y * 2u);
    pix = (workgroup_id * 32u) + uint2(x + 16u, y);
    v[1] = spd_reduce_load_source_image(tex, slice);
    spd_store(pix, v[1], 0u, slice);

    tex = (workgroup_id * 64u) + uint2(x * 2u, y * 2u + 32u);
    pix = (workgroup_id * 32u) + uint2(x, y + 16u);
    v[2] = spd_reduce_load_source_image(tex, slice);
    spd_store(pix, v[2], 0u, slice);

    tex = (workgroup_id * 64u) + uint2(x * 2u + 32u, y * 2u + 32u);
    pix = (workgroup_id * 32u) + uint2(x + 16u, y + 16u);
    v[3] = spd_reduce_load_source_image(tex, slice);
    spd_store(pix, v[3], 0u, slice);

    if (mips <= 1u)
        return;

    for (uint i = 0u; i < 4u; i++)
    {
        spd_store_intermediate(x, y, v[i]);
        GroupMemoryBarrierWithGroupSync();
        if (local_invocation_index < 64u)
        {
            v[i] = spd_reduce_intermediate(
                uint2(x * 2u + 0u, y * 2u + 0u),
                uint2(x * 2u + 1u, y * 2u + 0u),
                uint2(x * 2u + 0u, y * 2u + 1u),
                uint2(x * 2u + 1u, y * 2u + 1u));
            spd_store(workgroup_id * 16u + uint2(x + (i % 2u) * 8u, y + (i / 2u) * 8u), v[i], 1u, slice);
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (local_invocation_index < 64u)
    {
        spd_store_intermediate(x + 0u, y + 0u, v[0]);
        spd_store_intermediate(x + 8u, y + 0u, v[1]);
        spd_store_intermediate(x + 0u, y + 8u, v[2]);
        spd_store_intermediate(x + 8u, y + 8u, v[3]);
    }
}

void spd_downsample_next_four(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint base_mip, uint mips, uint slice)
{
    if (mips <= base_mip)
        return;
    GroupMemoryBarrierWithGroupSync();
    spd_downsample_mip_2(x, y, workgroup_id, local_invocation_index, base_mip, slice);

    if (mips <= base_mip + 1u)
        return;
    GroupMemoryBarrierWithGroupSync();
    spd_downsample_mip_3(x, y, workgroup_id, local_invocation_index, base_mip + 1u, slice);

    if (mips <= base_mip + 2u)
        return;
    GroupMemoryBarrierWithGroupSync();
    spd_downsample_mip_4(x, y, workgroup_id, local_invocation_index, base_mip + 2u, slice);

    if (mips <= base_mip + 3u)
        return;
    GroupMemoryBarrierWithGroupSync();
    spd_downsample_mip_5(x, y, workgroup_id, local_invocation_index, base_mip + 3u, slice);
}

void spd_downsample_mip_2(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint base_mip, uint slice)
{
    if (local_invocation_index < 64u)
    {
        float4 v = spd_reduce_intermediate(
            uint2(x * 2u + 0u, y * 2u + 0u),
            uint2(x * 2u + 1u, y * 2u + 0u),
            uint2(x * 2u + 0u, y * 2u + 1u),
            uint2(x * 2u + 1u, y * 2u + 1u));
        spd_store((workgroup_id * 8u) + uint2(x, y), v, base_mip, slice);
        spd_store_intermediate(x * 2u + y % 2u, y * 2u, v);
    }
}

void spd_downsample_mip_3(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint base_mip, uint slice)
{
    if (local_invocation_index < 16u)
    {
        float4 v = spd_reduce_intermediate(
            uint2(x * 4u + 0u + 0u, y * 4u + 0u),
            uint2(x * 4u + 2u + 0u, y * 4u + 0u),
            uint2(x * 4u + 0u + 1u, y * 4u + 2u),
            uint2(x * 4u + 2u + 1u, y * 4u + 2u));
        spd_store((workgroup_id * 4u) + uint2(x, y), v, base_mip, slice);
        spd_store_intermediate(x * 4u + y, y * 4u, v);
    }
}

void spd_downsample_mip_4(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint base_mip, uint slice)
{
    if (local_invocation_index < 4u)
    {
        float4 v = spd_reduce_intermediate(
            uint2(x * 8u + 0u + 0u + y * 2u, y * 8u + 0u),
            uint2(x * 8u + 4u + 0u + y * 2u, y * 8u + 0u),
            uint2(x * 8u + 0u + 1u + y * 2u, y * 8u + 4u),
            uint2(x * 8u + 4u + 1u + y * 2u, y * 8u + 4u));
        spd_store((workgroup_id * 2u) + uint2(x, y), v, base_mip, slice);
        spd_store_intermediate(x + y * 2u, 0u, v);
    }
}

void spd_downsample_mip_5(uint x, uint y, uint2 workgroup_id, uint local_invocation_index, uint base_mip, uint slice)
{
    if (local_invocation_index < 1u)
    {
        float4 v = spd_reduce_intermediate(uint2(0u, 0u), uint2(1u, 0u), uint2(2u, 0u), uint2(3u, 0u));
        spd_store(workgroup_id, v, base_mip, slice);
    }
}

void spd_downsample_mips_6_7(uint x, uint y, uint mips, uint slice)
{
    uint2 pix = uint2(x * 2u + 0u, y * 2u + 0u);
    float4 v0 = spd_reduce_load_4(
        uint2(x * 4u + 0u, y * 4u + 0u),
        uint2(x * 4u + 1u, y * 4u + 0u),
        uint2(x * 4u + 0u, y * 4u + 1u),
        uint2(x * 4u + 1u, y * 4u + 1u),
        slice);
    spd_store(pix, v0, 6u, slice);

    pix = uint2(x * 2u + 1u, y * 2u + 0u);
    float4 v1 = spd_reduce_load_4(
        uint2(x * 4u + 2u, y * 4u + 0u),
        uint2(x * 4u + 3u, y * 4u + 0u),
        uint2(x * 4u + 2u, y * 4u + 1u),
        uint2(x * 4u + 3u, y * 4u + 1u),
        slice);
    spd_store(pix, v1, 6u, slice);

    pix = uint2(x * 2u + 0u, y * 2u + 1u);
    float4 v2 = spd_reduce_load_4(
        uint2(x * 4u + 0u, y * 4u + 2u),
        uint2(x * 4u + 1u, y * 4u + 2u),
        uint2(x * 4u + 0u, y * 4u + 3u),
        uint2(x * 4u + 1u, y * 4u + 3u),
        slice);
    spd_store(pix, v2, 6u, slice);

    pix = uint2(x * 2u + 1u, y * 2u + 1u);
    float4 v3 = spd_reduce_load_4(
        uint2(x * 4u + 2u, y * 4u + 2u),
        uint2(x * 4u + 3u, y * 4u + 2u),
        uint2(x * 4u + 2u, y * 4u + 3u),
        uint2(x * 4u + 3u, y * 4u + 3u),
        slice);
    spd_store(pix, v3, 6u, slice);

    if (mips < 7u)
        return;

    float4 v = spd_reduce_4(v0, v1, v2, v3);
    spd_store(uint2(x, y), v, 7u, slice);
    spd_store_intermediate(x, y, v);
}

uint2 remap_for_wave_reduction(uint a)
{
    // This function maps linear thread IDs to 2D coordinates in a special pattern
    // to ensure that neighboring threads process neighboring pixels
    // For example, this transforms linear thread IDs 0,1,2,3 into a 2×2 square

    // Extract bits to form the X and Y coordinates: WGSL's insertBits and extractBits, written out.
    uint x = (((a >> 2u) & 7u) & ~1u) | (a & 1u);
    uint y = (((a >> 3u) & 7u) & ~3u) | ((a >> 1u) & 3u);

    return uint2(x, y);
}

// Texel `p` of face `slice` of `level`, clamped to the face.
float4 load_face(uint2 p, uint level, uint slice)
{
    Constants constants = get_constants();
    uint size = constants.face_size >> level;
    uint2 texel = min(p, uint2(size - 1u));
    StorageRef source = { constants.texture, level };
    return source.Load(uint2(slice * size + texel.x, texel.y));
}

// ffx_spd.h's SpdReduceLoadSourceImage4 of the four texels from `uv`, in place of Bevy's linear sample.
float4 spd_reduce_load_source_image(uint2 uv, uint slice)
{
    return spd_reduce_4(
        load_face(uv + uint2(0u, 0u), 0u, slice),
        load_face(uv + uint2(0u, 1u), 0u, slice),
        load_face(uv + uint2(1u, 0u), 0u, slice),
        load_face(uv + uint2(1u, 1u), 0u, slice));
}

void spd_store(uint2 pix, float4 value, uint mip, uint slice)
{
    Constants constants = get_constants();
    if (mip >= constants.mips)
        return;

    // Level mip + 1, as Bevy's mip_1 is binding 0 of the stores.
    uint size = constants.face_size >> (mip + 1u);
    if (any(pix >= size))
        return;

    StorageRef target = { constants.texture, mip + 1u };
    target.Store(uint2(slice * size + pix.x, pix.y), value);
}

void spd_store_intermediate(uint x, uint y, float4 value)
{
    spd_intermediate_r[x][y] = value.x;
    spd_intermediate_g[x][y] = value.y;
    spd_intermediate_b[x][y] = value.z;
    spd_intermediate_a[x][y] = value.w;
}

float4 spd_load_intermediate(uint x, uint y)
{
    return float4(spd_intermediate_r[x][y], spd_intermediate_g[x][y], spd_intermediate_b[x][y], spd_intermediate_a[x][y]);
}

float4 spd_reduce_intermediate(uint2 i0, uint2 i1, uint2 i2, uint2 i3)
{
    float4 v0 = spd_load_intermediate(i0.x, i0.y);
    float4 v1 = spd_load_intermediate(i1.x, i1.y);
    float4 v2 = spd_load_intermediate(i2.x, i2.y);
    float4 v3 = spd_load_intermediate(i3.x, i3.y);
    return spd_reduce_4(v0, v1, v2, v3);
}

float4 spd_reduce_load_4(uint2 i0, uint2 i1, uint2 i2, uint2 i3, uint slice)
{
    float4 v0 = load_face(i0, 6u, slice);
    float4 v1 = load_face(i1, 6u, slice);
    float4 v2 = load_face(i2, 6u, slice);
    float4 v3 = load_face(i3, 6u, slice);
    return spd_reduce_4(v0, v1, v2, v3);
}

float4 spd_reduce_4(float4 v0, float4 v1, float4 v2, float4 v3)
{
    return (v0 + v1 + v2 + v3) * 0.25;
}
