// The heap: every buffer, texture and sampler the GPU provider made, reached by the id its handle holds (C#'s
// GpuBuffer, GpuTexture and GpuSampler). A shader declares no resource of its own: it is handed references among its
// constants and reads and writes through them. A reference's id is clamped to the heap's size before use, as a GPU may
// fetch a descriptor before it knows a branch around the fetch is not taken.
//
// A buffer holds bytes laid out as C# packs a struct: 32-bit scalars and their vectors at their natural alignment,
// so a row is the same bytes on both sides. A texture is read sampled through its whole mip chain, or loaded and
// stored one level at a time as a storage image: level n of texture t is storage slot t * LevelsPerTexture + n.
module "Core/Heap";

// The most of each the heap holds: VulkanHeap's constants.
public static const uint HeapBuffers = 16384u;
public static const uint HeapTextures = 4096u;
public static const uint HeapSamplers = 256u;
public static const uint LevelsPerTexture = 16u;

[[vk::binding(0, 0)]] RWByteAddressBuffer heapBuffers[];
[[vk::binding(1, 0)]] Texture2D<float4> heapTextures2D[];
[[vk::binding(4, 0)]] Texture3D<float4> heapTextures3D[];
[[vk::binding(5, 0)]] Texture2D<uint> heapUintTextures2D[];
[[vk::binding(6, 0)]] [[vk::image_format("unknown")]] RWTexture2D<float4> heapStorage2D[];
[[vk::binding(8, 0)]] [[vk::image_format("unknown")]] RWTexture3D<float4> heapStorage3D[];
[[vk::binding(10, 0)]] SamplerState heapSamplers[];

uint ClampBufferId(uint id) { return min(id, HeapBuffers - 1u); }
uint ClampTextureId(uint id) { return min(id, HeapTextures - 1u); }
uint ClampSamplerId(uint id) { return min(id, HeapSamplers - 1u); }
uint ClampStorageSlot(uint id, uint level) { return (ClampTextureId(id) * LevelsPerTexture) + min(level, LevelsPerTexture - 1u); }

// A buffer of bytes, read and written at byte offsets: what holds words of more than one kind, as counts and the
// arguments of indirect passes do.
public struct BufferRef
{
    public uint id;

    public T Load<T>(uint offset)
    {
        return heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].Load<T>(offset);
    }

    public void Store<T>(uint offset, T value)
    {
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].Store<T>(offset, value);
    }

    // Adds value to the word at offset, no other lane's add splitting it, and hands back the word as it was.
    public uint InterlockedAdd(uint offset, uint value)
    {
        uint before;
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].InterlockedAdd(offset, value, before);
        return before;
    }

    // Sets the word at offset to value, no other lane's write splitting it, and hands back the word as it was.
    public uint InterlockedExchange(uint offset, uint value)
    {
        uint before;
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].InterlockedExchange(offset, value, before);
        return before;
    }

    // Keeps the greater of value and the word at offset.
    public void InterlockedMax(uint offset, uint value)
    {
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].InterlockedMax(offset, value);
    }

    // Keeps the less of value and the word at offset.
    public void InterlockedMin(uint offset, uint value)
    {
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].InterlockedMin(offset, value);
    }

    // Sets the bits of value in the word at offset.
    public void InterlockedOr(uint offset, uint value)
    {
        heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].InterlockedOr(offset, value);
    }

    // How many bytes the buffer holds.
    public property uint size
    {
        get
        {
            uint bytes;
            heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].GetDimensions(bytes);
            return bytes;
        }
    }
}

// A buffer of rows of T, read and written by index.
public struct ArrayRef<T>
{
    public uint id;

    public __subscript(uint index) -> T
    {
        get { return heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].Load<T>(index * sizeof(T)); }
        [nonmutating] set { heapBuffers[NonUniformResourceIndex(ClampBufferId(id))].Store<T>(index * sizeof(T), newValue); }
    }
}

public struct SamplerRef
{
    public uint id;

    public SamplerState Get() { return heapSamplers[NonUniformResourceIndex(ClampSamplerId(id))]; }
}

// A 2D texture read through its mip chain, or one level at a time.
public struct TextureRef
{
    public uint id;

    // The texture itself, for a read that these methods do not give.
    public Texture2D<float4> Get() { return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))]; }

    // A sample at the level that the derivatives of uv across the pixel pick.
    public float4 Sample(SamplerRef sampler, float2 uv)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].Sample(sampler.Get(), uv);
    }

    // A sample at the level that the derivatives of uv pick, moved by bias levels.
    public float4 SampleBias(SamplerRef sampler, float2 uv, float bias)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].SampleBias(sampler.Get(), uv, bias);
    }

    public float4 SampleLevel(SamplerRef sampler, float2 uv, float level)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].SampleLevel(sampler.Get(), uv, level);
    }

    public float4 SampleGrad(SamplerRef sampler, float2 uv, float2 ddx, float2 ddy)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].SampleGrad(sampler.Get(), uv, ddx, ddy);
    }

    public float4 Load(uint2 texel, uint level)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].Load(int3(texel, level));
    }

    // The red channel of the four texels around uv at level 0, as a bilinear sample would weigh them: x the lower left,
    // y the lower right, z the upper right and w the upper left.
    public float4 GatherRed(SamplerRef sampler, float2 uv)
    {
        return heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].GatherRed(sampler.Get(), uv);
    }

    // Texels across and down at a level.
    public uint2 GetSize(uint level)
    {
        uint width;
        uint height;
        uint levels;
        heapTextures2D[NonUniformResourceIndex(ClampTextureId(id))].GetDimensions(level, width, height, levels);
        return uint2(width, height);
    }
}

// A 2D texture of unsigned integers, loaded texel by texel: ids, counts, packed words.
public struct UintTextureRef
{
    public uint id;

    public uint Load(uint2 texel, uint level)
    {
        return heapUintTextures2D[NonUniformResourceIndex(ClampTextureId(id))].Load(int3(texel, level));
    }
}

public struct VolumeRef
{
    public uint id;

    public float4 SampleLevel(SamplerRef sampler, float3 uvw, float level)
    {
        return heapTextures3D[NonUniformResourceIndex(ClampTextureId(id))].SampleLevel(sampler.Get(), uvw, level);
    }

    public float4 Load(int3 texel, int level)
    {
        return heapTextures3D[NonUniformResourceIndex(ClampTextureId(id))].Load(int4(texel, level));
    }
}

// One level of a 2D texture, written and read as a storage image.
public struct StorageRef
{
    public uint id;
    public uint level;

    public float4 Load(uint2 texel)
    {
        return heapStorage2D[NonUniformResourceIndex(ClampStorageSlot(id, level))][texel];
    }

    public void Store(uint2 texel, float4 value)
    {
        heapStorage2D[NonUniformResourceIndex(ClampStorageSlot(id, level))][texel] = value;
    }

    public uint2 GetSize()
    {
        uint width;
        uint height;
        heapStorage2D[NonUniformResourceIndex(ClampStorageSlot(id, level))].GetDimensions(width, height);
        return uint2(width, height);
    }
}

// One level of a 3D texture as a storage image.
public struct StorageVolumeRef
{
    public uint id;
    public uint level;

    public float4 Load(uint3 texel)
    {
        return heapStorage3D[NonUniformResourceIndex(ClampStorageSlot(id, level))][texel];
    }

    public void Store(uint3 texel, float4 value)
    {
        heapStorage3D[NonUniformResourceIndex(ClampStorageSlot(id, level))][texel] = value;
    }

    public uint3 GetSize()
    {
        uint3 size;
        heapStorage3D[NonUniformResourceIndex(ClampStorageSlot(id, level))].GetDimensions(size.x, size.y, size.z);
        return size;
    }
}

// The row of an image in the render graph's image table: C#'s ImageRow.
struct ImageRow
{
    float4 defaultValue;
    uint texture;
    uint firstWrite;
    uint layers;
    // A bit for each write, by its number, that runs after the write that runs first.
    uint earlier;
};

// An image of an image key, which gems share through the render graph: C#'s ImageRef. A read gives the key's default
// while no pass writes the image in the frame. The first write of the frame overwrites the image, and each later write
// multiplies into it. An image of more than one layer is a 3D texture with a slice for each layer. A pass takes its
// ImageRef from its constants, so each texture id is the same across the draw or the dispatch.
public struct ImageRef
{
    public uint table;
    public uint slot;
    public uint write;
    public uint unused;

    // The texel at layer, or the key's default when no pass writes the image. Use it in a pass that reads the image.
    public float4 Load(uint2 texel, uint layer)
    {
        ImageRow row = GetRow();
        if (row.texture == 0u)
            return row.defaultValue;

        uint id = ClampTextureId(row.texture);
        if (row.layers > 1u)
            return heapTextures3D[id].Load(int4(int3(texel, layer), 0));

        return heapTextures2D[id].Load(int3(texel, 0));
    }

    // What the writes that ran before this pass left at the texel and layer, or the key's default when none ran. Use it
    // in a pass that writes the image, or that reads its earlier writes (RenderGraph.ReadEarlier).
    public float4 LoadEarlier(uint2 texel, uint layer)
    {
        ImageRow row = GetRow();
        if (row.texture == 0u || write == 0u || write > 31u || (row.earlier & (1u << write)) == 0u)
            return row.defaultValue;

        uint slot = ClampStorageSlot(row.texture, 0u);
        if (row.layers > 1u)
            return heapStorage3D[slot][uint3(texel, layer)];

        return heapStorage2D[slot][texel];
    }

    // Writes value at the texel and layer, or multiplies it into the texel when an earlier write ran. Use it in a pass
    // that writes the image. A later write of 1 leaves the texel as it is, so it stores nothing.
    public void Store(uint2 texel, uint layer, float4 value)
    {
        ImageRow row = GetRow();
        bool isFirst = row.firstWrite == write;
        if (!isFirst && all(value == float4(1.0)))
            return;

        uint slot = ClampStorageSlot(row.texture, 0u);
        if (row.layers > 1u)
        {
            uint3 at = uint3(texel, layer);
            heapStorage3D[slot][at] = isFirst ? value : value * heapStorage3D[slot][at];
            return;
        }

        heapStorage2D[slot][texel] = isFirst ? value : value * heapStorage2D[slot][texel];
    }

    ImageRow GetRow()
    {
        BufferRef rows = { table };
        return rows.Load<ImageRow>(slot * 32u);
    }
}
