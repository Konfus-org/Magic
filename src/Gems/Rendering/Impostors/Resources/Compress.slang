// The block compression of the impostor atlases after their bake: BC3 for the albedo with its coverage, BC5 for the two
// channels of the normal and of the occlusion and roughness, and BC4 for the depth. A thread encodes one block of 4 by
// 4 texels of one level of an atlas into a buffer, which the renderer then copies into the level of the compressed
// texture (Impostors/Renderer.cs).
//
// Source: a port of the compute shaders of Betsy, Matias N. Goldberg, https://github.com/darksylinc/betsy, commit
// cc723dcae9a6783ae572f64d12a90d60ef8d631a, MIT (THIRD-PARTY-NOTICES.md): bin/Data/bc1.glsl for the colour block and
// bin/Data/bc4.glsl for the block of one channel, whose own source is Rich Geldreich's and Fabian Giesen's work that
// they name. BC3 is a BC4 block of the alpha and a BC1 block of the colour, and BC5 is two BC4 blocks.
//
// Changes from the source: a thread encodes a whole block (the source's BC4 gives 4 threads to a block, which merge
// their minima, maxima and masks in shared memory); the BC1 dither and the STB_DXT rounding bias are left out; the
// number of refinements of a colour block is 2; the tables are in BcTables.slang; the blocks go to a buffer at the byte
// offset that the pass header gives, not to an image; and the source texels come from a storage image of the atlas.
module "Impostors/Compress";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Impostors.BcTables;

static const float FLT_MAX = 3.4e38;
static const uint REFINEMENTS = 2u;

// The pass header: x the heap id of the atlas, y the heap id of the buffer, z the byte offset of the level in the
// buffer, w the level of the atlas in its low 8 bits, and the channels to encode in the next two 4 bit groups.
struct CompressHeader
{
    StorageRef atlas;
    BufferRef blocks;
    uint offset;
    uint channel_a;
    uint channel_b;
};

CompressHeader LoadCompressHeader()
{
    GpuConstants header = GetPassHeader();
    CompressHeader result;
    result.atlas = { header.x, header.w & 255u };
    result.blocks = { header.y };
    result.offset = header.z;
    result.channel_a = (header.w >> 8u) & 15u;
    result.channel_b = (header.w >> 12u) & 15u;
    return result;
}

// The 16 texels of a block, as bytes from 0 to 255 in each channel, row by row.
struct Block
{
    float4 texels[16];
}

// The block at block_id of the atlas.
Block load_block(StorageRef atlas, uint2 block_id)
{
    Block block;
    for (uint i = 0u; i < 16u; i++)
    {
        uint2 texel = block_id * 4u + uint2(i & 3u, i >> 2u);
        block.texels[i] = round(atlas.Load(texel) * 255.0);
    }

    return block;
}

float3 decode_rgb(uint value)
{
    return float3(float(value & 255u), float((value >> 8u) & 255u), float((value >> 16u) & 255u));
}

uint encode_rgb(float3 rgb)
{
    return uint(rgb.x) | (uint(rgb.y) << 8u) | (uint(rgb.z) << 16u);
}

float max3(float a, float b, float c) { return max(a, max(b, c)); }

// bc4.glsl: a block of 16 values from 0 to 255, as 8 bytes. The endpoints are the least and the greatest value, and the
// indices are the optimal ones for them (Fabian Giesen, "DXT5 alpha block index determination").
uint2 encode_bc4(float values[16])
{
    float min_value = values[0];
    float max_value = values[0];
    for (uint i = 1u; i < 16u; i++)
    {
        min_value = min(min_value, values[i]);
        max_value = max(max_value, values[i]);
    }

    float dist = max_value - min_value;
    float dist4 = dist * 4.0;
    float dist2 = dist * 2.0;
    float bias = (dist < 8.0) ? (dist - 1.0) : (trunc(dist * 0.5) + 2.0);
    bias -= min_value * 7.0;

    uint mask0 = 0u;
    uint mask1 = 0u;
    for (uint i = 0u; i < 16u; i++)
    {
        float a = values[i] * 7.0 + bias;
        int index = 0;
        if (a >= dist4)
        {
            index = 4;
            a -= dist4;
        }

        if (a >= dist2)
        {
            index += 2;
            a -= dist2;
        }

        if (a >= dist)
            index += 1;

        // A linear index from 0 for the minimum to 7 for the maximum, as the DXT index (0 and 1 are the endpoints).
        index = -index & 7;
        index ^= (2 > index) ? 1 : 0;

        uint bits = 16u + i * 3u;
        if (bits < 32u)
        {
            mask0 |= uint(index) << bits;
            if (bits + 3u > 32u)
                mask1 |= uint(index) >> (32u - bits);
        }
        else
        {
            mask1 |= uint(index) << (bits - 32u);
        }
    }

    return uint2(uint(max_value) | (uint(min_value) << 8u) | mask0, mask1);
}

float get_channel(float4 texel, uint channel)
{
    return channel == 0u ? texel.x : (channel == 1u ? texel.y : (channel == 2u ? texel.z : texel.w));
}

uint2 encode_channel(float4 texels[16], uint channel)
{
    float values[16];
    for (uint i = 0u; i < 16u; i++)
    {
        values[i] = get_channel(texels[i], channel);
    }

    return encode_bc4(values);
}

// bc1.glsl, from here to the last function: stb_dxt's colour block encoder.
float3 rgb565_to_888(float rgb565)
{
    float3 value;
    value.x = floor(rgb565 / 2048.0);
    value.y = floor(fmod(rgb565, 2048.0) / 32.0);
    value.z = floor(fmod(rgb565, 32.0));
    return floor(value * float3(8.25, 4.0625, 8.25));
}

float rgb888_to_565(float3 rgb)
{
    rgb.rb = floor(rgb.rb * 31.0 / 255.0 + 0.5);
    rgb.g = floor(rgb.g * 63.0 / 255.0 + 0.5);
    return rgb.r * 2048.0 + rgb.g * 32.0 + rgb.b;
}

float3 lerp13(float3 a, float3 b) { return floor((2.0 * a + b) / 3.0); }

void eval_colors(out float3 colors[4], float c0, float c1)
{
    colors[0] = rgb565_to_888(c0);
    colors[1] = rgb565_to_888(c1);
    colors[2] = lerp13(colors[0], colors[1]);
    colors[3] = lerp13(colors[1], colors[0]);
}

// The first guess of the endpoints: the extremes of the block along its principal axis, by the power method.
void optimize_colors_block(uint block[16], out float out_min_endpoint, out float out_max_endpoint)
{
    float3 average = decode_rgb(block[0]);
    float3 min_color = average;
    float3 max_color = average;
    for (int i = 1; i < 16; i++)
    {
        float3 color = decode_rgb(block[i]);
        average += color;
        min_color = min(min_color, color);
        max_color = max(max_color, color);
    }

    average = round(average / 16.0);

    float cov[6] = { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };
    for (int i = 0; i < 16; i++)
    {
        float3 diff = decode_rgb(block[i]) - average;
        cov[0] += diff.r * diff.r;
        cov[1] += diff.r * diff.g;
        cov[2] += diff.r * diff.b;
        cov[3] += diff.g * diff.g;
        cov[4] += diff.g * diff.b;
        cov[5] += diff.b * diff.b;
    }

    for (int i = 0; i < 6; i++)
    {
        cov[i] /= 255.0;
    }

    float3 axis = max_color - min_color;
    for (int iteration = 0; iteration < 4; iteration++)
    {
        float r = axis.r * cov[0] + axis.g * cov[1] + axis.b * cov[2];
        float g = axis.r * cov[1] + axis.g * cov[3] + axis.b * cov[4];
        float b = axis.r * cov[2] + axis.g * cov[4] + axis.b * cov[5];
        axis = float3(r, g, b);
    }

    float magnitude = max3(abs(axis.r), abs(axis.g), abs(axis.b));
    float3 v;
    if (magnitude < 4.0)
    {
        // Too small: the luminance, with the JPEG YCbCr coefficients times 1000.
        v = float3(299.0, 587.0, 114.0);
    }
    else
    {
        v = trunc(axis * (512.0 / magnitude));
    }

    float3 min_endpoint = float3(0.0);
    float3 max_endpoint = float3(0.0);
    float min_dot = FLT_MAX;
    float max_dot = -FLT_MAX;
    for (int i = 0; i < 16; i++)
    {
        float3 color = decode_rgb(block[i]);
        float d = dot(color, v);
        if (d < min_dot)
        {
            min_dot = d;
            min_endpoint = color;
        }

        if (d > max_dot)
        {
            max_dot = d;
            max_endpoint = color;
        }
    }

    out_min_endpoint = rgb888_to_565(min_endpoint);
    out_max_endpoint = rgb888_to_565(max_endpoint);
}

// The index of each texel, 2 bits each, from the nearest of the 4 colours along their axis.
uint match_colors_block(uint block[16], float3 colors[4])
{
    uint mask = 0u;
    float3 direction = colors[0] - colors[1];
    float stops[4];
    for (int i = 0; i < 4; i++)
    {
        stops[i] = dot(colors[i], direction);
    }

    float c0_point = trunc((stops[1] + stops[3]) * 0.5);
    float half_point = trunc((stops[3] + stops[2]) * 0.5);
    float c3_point = trunc((stops[2] + stops[0]) * 0.5);
    for (uint i = 16u; i-- > 0u;)
    {
        float d = dot(decode_rgb(block[i]), direction);
        mask <<= 2u;
        if (d < half_point)
            mask |= ((d < c0_point) ? 1u : 3u);
        else
            mask |= ((d < c3_point) ? 2u : 0u);
    }

    return mask;
}

// A least squares fit of the endpoints to the indices, or the table's endpoints for a block of one index. True when an
// endpoint changed.
bool refine_block(uint block[16], uint mask, inout float min_endpoint, inout float max_endpoint)
{
    float new_min;
    float new_max;
    float old_min = min_endpoint;
    float old_max = max_endpoint;
    if ((mask ^ (mask << 2u)) < 4u)
    {
        // All texels have the same index.
        float3 sum = float3(8.0 / 255.0);
        for (int i = 0; i < 16; i++)
        {
            sum += decode_rgb(block[i]) / 255.0;
        }

        sum = floor(sum * (255.0 / 16.0));
        uint r = BC1_MATCH5[uint(sum.r)];
        uint g = BC1_MATCH6[uint(sum.g)];
        uint b = BC1_MATCH5[uint(sum.b)];
        new_max = float(r & 255u) * 2048.0 + float(g & 255u) * 32.0 + float(b & 255u);
        new_min = float(r >> 8u) * 2048.0 + float(g >> 8u) * 32.0 + float(b >> 8u);
    }
    else
    {
        static const float w1_table[4] = { 3.0, 0.0, 2.0, 1.0 };
        static const float products[4] = { 589824.0, 2304.0, 262402.0, 66562.0 };
        float accumulator = 0.0;
        uint remaining = mask;
        float3 at1 = float3(0.0);
        float3 at2 = float3(0.0);
        for (int i = 0; i < 16; i++, remaining >>= 2u)
        {
            float3 color = decode_rgb(block[i]);
            uint step = remaining & 3u;
            accumulator += products[step];
            at1 += color * w1_table[step];
            at2 += color;
        }

        at2 = 3.0 * at2 - at1;
        float xx = floor(accumulator / 65535.0);
        float yy = floor(fmod(accumulator, 65535.0) / 256.0);
        float xy = fmod(accumulator, 256.0);
        float2 scale;
        scale.x = 3.0 * 31.0 / 255.0 / (xx * yy - xy * xy);
        scale.y = scale.x * 63.0 / 31.0;
        float3 max_value = clamp(floor((at1 * yy - at2 * xy) * scale.xyx + 0.5), float3(0.0), float3(31.0, 63.0, 31.0));
        new_max = max_value.x * 2048.0 + max_value.y * 32.0 + max_value.z;
        float3 min_value = clamp(floor((at2 * xx - at1 * xy) * scale.xyx + 0.5), float3(0.0), float3(31.0, 63.0, 31.0));
        new_min = min_value.x * 2048.0 + min_value.y * 32.0 + min_value.z;
    }

    min_endpoint = new_min;
    max_endpoint = new_max;
    return old_min != new_min || old_max != new_max;
}

// A block of 16 colours as 8 bytes.
uint2 encode_bc1(uint block[16])
{
    bool is_one_color = true;
    for (int i = 1; i < 16; i++)
    {
        is_one_color = is_one_color && block[0] == block[i];
    }

    float max_endpoint;
    float min_endpoint;
    uint mask = 0u;
    if (is_one_color)
    {
        uint3 rgb = uint3(decode_rgb(block[0]));
        uint r = BC1_MATCH5[rgb.r];
        uint g = BC1_MATCH6[rgb.g];
        uint b = BC1_MATCH5[rgb.b];
        mask = 0xAAAAAAAAu;
        max_endpoint = float(r & 255u) * 2048.0 + float(g & 255u) * 32.0 + float(b & 255u);
        min_endpoint = float(r >> 8u) * 2048.0 + float(g >> 8u) * 32.0 + float(b >> 8u);
    }
    else
    {
        optimize_colors_block(block, min_endpoint, max_endpoint);
        if (min_endpoint != max_endpoint)
        {
            float3 colors[4];
            // The endpoints are inverted: the maximum is the first colour.
            eval_colors(colors, max_endpoint, min_endpoint);
            mask = match_colors_block(block, colors);
        }

        bool is_done = false;
        for (uint i = 0u; i < REFINEMENTS && !is_done; i++)
        {
            uint last_mask = mask;
            if (refine_block(block, mask, min_endpoint, max_endpoint))
            {
                if (min_endpoint != max_endpoint)
                {
                    float3 colors[4];
                    eval_colors(colors, max_endpoint, min_endpoint);
                    mask = match_colors_block(block, colors);
                }
                else
                {
                    mask = 0u;
                    is_done = true;
                }
            }

            is_done = mask == last_mask || is_done;
        }
    }

    if (max_endpoint < min_endpoint)
    {
        float swap = min_endpoint;
        min_endpoint = max_endpoint;
        max_endpoint = swap;
        mask ^= 0x55555555u;
    }

    return uint2(uint(max_endpoint) | (uint(min_endpoint) << 16u), mask);
}

void store_block(CompressHeader header, uint2 block_id, uint2 blocks_across, uint block_bytes, uint part, uint2 words)
{
    uint at = header.offset + (block_id.y * blocks_across.x + block_id.x) * block_bytes + part * 8u;
    header.blocks.Store<uint>(at, words.x);
    header.blocks.Store<uint>(at + 4u, words.y);
}

// BC3: 16 bytes a block, the alpha as a BC4 block and then the colour as a BC1 block.
[shader("compute")]
[numthreads(8, 8, 1)]
public void EncodeBc3(uint3 id : SV_DispatchThreadID)
{
    CompressHeader header = LoadCompressHeader();
    uint2 blocks = header.atlas.GetSize() / 4u;
    if (any(id.xy >= blocks))
        return;

    Block block = load_block(header.atlas, id.xy);
    uint packed[16];
    for (uint i = 0u; i < 16u; i++)
    {
        packed[i] = encode_rgb(block.texels[i].rgb);
    }

    store_block(header, id.xy, blocks, 16u, 0u, encode_channel(block.texels, 3u));
    store_block(header, id.xy, blocks, 16u, 1u, encode_bc1(packed));
}

// BC5: 16 bytes a block, a BC4 block of each of two channels.
[shader("compute")]
[numthreads(8, 8, 1)]
public void EncodeBc5(uint3 id : SV_DispatchThreadID)
{
    CompressHeader header = LoadCompressHeader();
    uint2 blocks = header.atlas.GetSize() / 4u;
    if (any(id.xy >= blocks))
        return;

    Block block = load_block(header.atlas, id.xy);
    store_block(header, id.xy, blocks, 16u, 0u, encode_channel(block.texels, header.channel_a));
    store_block(header, id.xy, blocks, 16u, 1u, encode_channel(block.texels, header.channel_b));
}

// BC4: 8 bytes a block, one channel.
[shader("compute")]
[numthreads(8, 8, 1)]
public void EncodeBc4(uint3 id : SV_DispatchThreadID)
{
    CompressHeader header = LoadCompressHeader();
    uint2 blocks = header.atlas.GetSize() / 4u;
    if (any(id.xy >= blocks))
        return;

    Block block = load_block(header.atlas, id.xy);
    store_block(header, id.xy, blocks, 8u, 0u, encode_channel(block.texels, header.channel_a));
}
