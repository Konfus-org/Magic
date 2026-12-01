// Generates a hierarchical depth buffer. A port of Bevy's
// crates/bevy_core_pipeline/src/mip_generation/experimental/downsample_depth.wesl, Bevy v0.20.1, MIT or Apache-2.0,
// used under MIT (THIRD-PARTY-NOTICES.md). Bevy bases it on FidelityFX SPD v2.1
// https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/d7531ae47d8b36a5d4025663e731a47a38be882f/sdk/include/FidelityFX/gpu/spd/ffx_spd.h#L528
//
// `mip_0` may be of any size, but `mip_1` and down must have side lengths that are powers of two. `mip_n` is level
// n - 1 of the depth pyramid.
//
// Changes from the source:
// - The depth, the sampler and the pyramid are heap references in the pass header, with max_mip_level in its w. Each
//   mip is a storage view of one level of the pyramid, not a binding of its own.
// - Only the single-sampled depth buffer is read: Magic has no multisampled depth and no meshlets.
// - WGSL's insertBits, extractBits and countLeadingZeros are functions of this module.
module "GpuCulling/DownsampleDepth";
import Core.Heap;
import Core.Pass;

groupshared float intermediate_memory[16][16];

// The depth buffer: mip_0.
TextureRef GetMip0() { return { GetPassHeader().x }; }

SamplerRef GetSampler() { return { GetPassHeader().y }; }

// Mip n of the pyramid, for n from 1.
StorageRef GetMip(uint n) { return { GetPassHeader().z, n - 1u }; }

uint GetMaxMipLevel() { return GetPassHeader().w; }

[shader("compute")]
[numthreads(256, 1, 1)]
public void DownsampleDepthFirst(uint3 workgroup_id : SV_GroupID, uint local_invocation_index : SV_GroupIndex)
{
    uint2 sub_xy = remap_for_wave_reduction(local_invocation_index % 64u);
    uint x = sub_xy.x + 8u * ((local_invocation_index >> 6u) % 2u);
    uint y = sub_xy.y + 8u * (local_invocation_index >> 7u);

    downsample_mips_0_and_1(x, y, workgroup_id.xy, local_invocation_index);

    downsample_mips_2_to_5(x, y, workgroup_id.xy, local_invocation_index);
}

[shader("compute")]
[numthreads(256, 1, 1)]
public void DownsampleDepthSecond(uint local_invocation_index : SV_GroupIndex)
{
    uint2 sub_xy = remap_for_wave_reduction(local_invocation_index % 64u);
    uint x = sub_xy.x + 8u * ((local_invocation_index >> 6u) % 2u);
    uint y = sub_xy.y + 8u * (local_invocation_index >> 7u);

    downsample_mips_6_and_7(x, y);

    downsample_mips_8_to_11(x, y, local_invocation_index);
}

void downsample_mips_0_and_1(uint x, uint y, uint2 workgroup_id, uint local_invocation_index)
{
    float4 v;

    uint2 tex = workgroup_id * 64u + uint2(x * 2u, y * 2u);
    uint2 pix = workgroup_id * 32u + uint2(x, y);
    v[0] = reduce_load_mip_0(tex);
    GetMip(1u).Store(pix, float4(v[0]));

    tex = workgroup_id * 64u + uint2(x * 2u + 32u, y * 2u);
    pix = workgroup_id * 32u + uint2(x + 16u, y);
    v[1] = reduce_load_mip_0(tex);
    GetMip(1u).Store(pix, float4(v[1]));

    tex = workgroup_id * 64u + uint2(x * 2u, y * 2u + 32u);
    pix = workgroup_id * 32u + uint2(x, y + 16u);
    v[2] = reduce_load_mip_0(tex);
    GetMip(1u).Store(pix, float4(v[2]));

    tex = workgroup_id * 64u + uint2(x * 2u + 32u, y * 2u + 32u);
    pix = workgroup_id * 32u + uint2(x + 16u, y + 16u);
    v[3] = reduce_load_mip_0(tex);
    GetMip(1u).Store(pix, float4(v[3]));

    if (GetMaxMipLevel() <= 1u)
        return;

    for (uint i = 0u; i < 4u; i++)
    {
        intermediate_memory[x][y] = v[i];
        GroupMemoryBarrierWithGroupSync();
        if (local_invocation_index < 64u)
        {
            v[i] = reduce_4(float4(
                intermediate_memory[x * 2u + 0u][y * 2u + 0u],
                intermediate_memory[x * 2u + 1u][y * 2u + 0u],
                intermediate_memory[x * 2u + 0u][y * 2u + 1u],
                intermediate_memory[x * 2u + 1u][y * 2u + 1u]));
            pix = workgroup_id * 16u + uint2(x + (i % 2u) * 8u, y + (i / 2u) * 8u);
            GetMip(2u).Store(pix, float4(v[i]));
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (local_invocation_index < 64u)
    {
        intermediate_memory[x + 0u][y + 0u] = v[0];
        intermediate_memory[x + 8u][y + 0u] = v[1];
        intermediate_memory[x + 0u][y + 8u] = v[2];
        intermediate_memory[x + 8u][y + 8u] = v[3];
    }
}

void downsample_mips_2_to_5(uint x, uint y, uint2 workgroup_id, uint local_invocation_index)
{
    if (GetMaxMipLevel() <= 2u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_2(x, y, workgroup_id, local_invocation_index);

    if (GetMaxMipLevel() <= 3u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_3(x, y, workgroup_id, local_invocation_index);

    if (GetMaxMipLevel() <= 4u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_4(x, y, workgroup_id, local_invocation_index);

    if (GetMaxMipLevel() <= 5u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_5(workgroup_id, local_invocation_index);
}

void downsample_mip_2(uint x, uint y, uint2 workgroup_id, uint local_invocation_index)
{
    if (local_invocation_index < 64u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 2u + 0u][y * 2u + 0u],
            intermediate_memory[x * 2u + 1u][y * 2u + 0u],
            intermediate_memory[x * 2u + 0u][y * 2u + 1u],
            intermediate_memory[x * 2u + 1u][y * 2u + 1u]));
        GetMip(3u).Store(workgroup_id * 8u + uint2(x, y), float4(v));
        intermediate_memory[x * 2u + y % 2u][y * 2u] = v;
    }
}

void downsample_mip_3(uint x, uint y, uint2 workgroup_id, uint local_invocation_index)
{
    if (local_invocation_index < 16u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 4u + 0u + 0u][y * 4u + 0u],
            intermediate_memory[x * 4u + 2u + 0u][y * 4u + 0u],
            intermediate_memory[x * 4u + 0u + 1u][y * 4u + 2u],
            intermediate_memory[x * 4u + 2u + 1u][y * 4u + 2u]));
        GetMip(4u).Store(workgroup_id * 4u + uint2(x, y), float4(v));
        intermediate_memory[x * 4u + y][y * 4u] = v;
    }
}

void downsample_mip_4(uint x, uint y, uint2 workgroup_id, uint local_invocation_index)
{
    if (local_invocation_index < 4u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 8u + 0u + 0u + y * 2u][y * 8u + 0u],
            intermediate_memory[x * 8u + 4u + 0u + y * 2u][y * 8u + 0u],
            intermediate_memory[x * 8u + 0u + 1u + y * 2u][y * 8u + 4u],
            intermediate_memory[x * 8u + 4u + 1u + y * 2u][y * 8u + 4u]));
        GetMip(5u).Store(workgroup_id * 2u + uint2(x, y), float4(v));
        intermediate_memory[x + y * 2u][0u] = v;
    }
}

void downsample_mip_5(uint2 workgroup_id, uint local_invocation_index)
{
    if (local_invocation_index < 1u)
    {
        float v = reduce_4(float4(
            intermediate_memory[0u][0u],
            intermediate_memory[1u][0u],
            intermediate_memory[2u][0u],
            intermediate_memory[3u][0u]));
        GetMip(6u).Store(workgroup_id, float4(v));
    }
}

void downsample_mips_6_and_7(uint x, uint y)
{
    float4 v;

    uint2 tex = uint2(x * 4u + 0u, y * 4u + 0u);
    uint2 pix = uint2(x * 2u + 0u, y * 2u + 0u);
    v[0] = reduce_load_mip_6(tex);
    GetMip(7u).Store(pix, float4(v[0]));

    tex = uint2(x * 4u + 2u, y * 4u + 0u);
    pix = uint2(x * 2u + 1u, y * 2u + 0u);
    v[1] = reduce_load_mip_6(tex);
    GetMip(7u).Store(pix, float4(v[1]));

    tex = uint2(x * 4u + 0u, y * 4u + 2u);
    pix = uint2(x * 2u + 0u, y * 2u + 1u);
    v[2] = reduce_load_mip_6(tex);
    GetMip(7u).Store(pix, float4(v[2]));

    tex = uint2(x * 4u + 2u, y * 4u + 2u);
    pix = uint2(x * 2u + 1u, y * 2u + 1u);
    v[3] = reduce_load_mip_6(tex);
    GetMip(7u).Store(pix, float4(v[3]));

    if (GetMaxMipLevel() <= 7u)
        return;

    float vr = reduce_4(v);
    GetMip(8u).Store(uint2(x, y), float4(vr));
    intermediate_memory[x][y] = vr;
}

void downsample_mips_8_to_11(uint x, uint y, uint local_invocation_index)
{
    if (GetMaxMipLevel() <= 8u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_8(x, y, local_invocation_index);

    if (GetMaxMipLevel() <= 9u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_9(x, y, local_invocation_index);

    if (GetMaxMipLevel() <= 10u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_10(x, y, local_invocation_index);

    if (GetMaxMipLevel() <= 11u)
        return;
    GroupMemoryBarrierWithGroupSync();
    downsample_mip_11(local_invocation_index);
}

void downsample_mip_8(uint x, uint y, uint local_invocation_index)
{
    if (local_invocation_index < 64u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 2u + 0u][y * 2u + 0u],
            intermediate_memory[x * 2u + 1u][y * 2u + 0u],
            intermediate_memory[x * 2u + 0u][y * 2u + 1u],
            intermediate_memory[x * 2u + 1u][y * 2u + 1u]));
        GetMip(9u).Store(uint2(x, y), float4(v));
        intermediate_memory[x * 2u + y % 2u][y * 2u] = v;
    }
}

void downsample_mip_9(uint x, uint y, uint local_invocation_index)
{
    if (local_invocation_index < 16u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 4u + 0u + 0u][y * 4u + 0u],
            intermediate_memory[x * 4u + 2u + 0u][y * 4u + 0u],
            intermediate_memory[x * 4u + 0u + 1u][y * 4u + 2u],
            intermediate_memory[x * 4u + 2u + 1u][y * 4u + 2u]));
        GetMip(10u).Store(uint2(x, y), float4(v));
        intermediate_memory[x * 4u + y][y * 4u] = v;
    }
}

void downsample_mip_10(uint x, uint y, uint local_invocation_index)
{
    if (local_invocation_index < 4u)
    {
        float v = reduce_4(float4(
            intermediate_memory[x * 8u + 0u + 0u + y * 2u][y * 8u + 0u],
            intermediate_memory[x * 8u + 4u + 0u + y * 2u][y * 8u + 0u],
            intermediate_memory[x * 8u + 0u + 1u + y * 2u][y * 8u + 4u],
            intermediate_memory[x * 8u + 4u + 1u + y * 2u][y * 8u + 4u]));
        GetMip(11u).Store(uint2(x, y), float4(v));
        intermediate_memory[x + y * 2u][0u] = v;
    }
}

void downsample_mip_11(uint local_invocation_index)
{
    if (local_invocation_index < 1u)
    {
        float v = reduce_4(float4(
            intermediate_memory[0u][0u],
            intermediate_memory[1u][0u],
            intermediate_memory[2u][0u],
            intermediate_memory[3u][0u]));
        GetMip(12u).Store(uint2(0u, 0u), float4(v));
    }
}

uint2 remap_for_wave_reduction(uint a)
{
    return uint2(
        insert_bits(extract_bits(a, 2u, 3u), a, 0u, 1u),
        insert_bits(extract_bits(a, 3u, 3u), extract_bits(a, 1u, 2u), 0u, 2u));
}

float reduce_load_mip_0(uint2 tex)
{
    float a = load_mip_0(tex.x, tex.y);
    float b = load_mip_0(tex.x + 1u, tex.y);
    float c = load_mip_0(tex.x, tex.y + 1u);
    float d = load_mip_0(tex.x + 1u, tex.y + 1u);
    return reduce_4(float4(a, b, c, d));
}

float reduce_load_mip_6(uint2 tex)
{
    StorageRef mip_6 = GetMip(6u);
    return reduce_4(float4(
        mip_6.Load(tex + uint2(0u, 0u)).r,
        mip_6.Load(tex + uint2(0u, 1u)).r,
        mip_6.Load(tex + uint2(1u, 0u)).r,
        mip_6.Load(tex + uint2(1u, 1u)).r));
}

// Loads the top mip level at virtual position (x, y).
//
// This is the value that *would be* returned from sampling a scaled depth buffer with side lengths rounded up to the
// next power of two, without actually constructing such a depth buffer.
//
// See the comments in `ViewDepthPyramid::downsample_depth` for more information (in C#, Renderer.BuildDepthPyramid).
float load_mip_0(uint x, uint y)
{
    TextureRef mip_0 = GetMip0();
    uint2 actual_size = mip_0.GetSize(0u);
    uint2 virtual_size = uint2(next_power_of_two(actual_size.x), next_power_of_two(actual_size.y));
    float2 virtual_uv = (float2(float(x), float(y)) + 0.5) / float2(virtual_size);
    return reduce_4(mip_0.GatherRed(GetSampler(), virtual_uv));
}

float reduce_4(float4 v)
{
    return min(min(v.x, v.y), min(v.z, v.w));
}

// Returns the next power of two of x.
//
// If x is itself a power of two, this still returns the *next* power of two. This is different from Rust's
// `next_power_of_two` function.
uint next_power_of_two(uint x)
{
    return 1u << (32u - count_leading_zeros(x));
}

// WGSL's countLeadingZeros, for x above 0.
uint count_leading_zeros(uint x)
{
    return 31u - firstbithigh(x);
}

// WGSL's extractBits for an unsigned e: count bits of e from bit offset.
uint extract_bits(uint e, uint offset, uint count)
{
    return (e >> offset) & ((1u << count) - 1u);
}

// WGSL's insertBits: e with its count bits from bit offset set to the low bits of newbits.
uint insert_bits(uint e, uint newbits, uint offset, uint count)
{
    uint mask = ((1u << count) - 1u) << offset;
    return (e & ~mask) | ((newbits << offset) & mask);
}
