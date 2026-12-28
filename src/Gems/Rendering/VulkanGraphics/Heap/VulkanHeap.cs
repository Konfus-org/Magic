using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// The bindless heap: one descriptor set that every shader reads, with an array for each kind of resource.
/// </summary>
/// <remarks>
/// Each resource is at the index that its handle holds. A texture takes its index in every array that its kind and
/// format can be read through, and a slot for each mip level in the storage arrays. Thus one id reaches it however a
/// shader declares it. The set is bound once per pass and never changes shape. Only its contents change as resources
/// come and go. Core's shader module <c>Core/Heap.slang</c> declares the arrays that the shaders read. It owns the
/// sizes and the bindings, and the constants here must be the same.
/// </remarks>
internal sealed unsafe class VulkanHeap : Disposable
{
    /// <summary>
    /// The most textures the heap holds; a texture's id is below this.
    /// </summary>
    /// <remarks>
    /// It is <c>HeapTextures</c> of <c>Core/Heap.slang</c>.
    /// </remarks>
    public const uint MaxTextures = 4096;

    /// <summary>
    /// The most buffers the heap holds.
    /// </summary>
    /// <remarks>
    /// It is <c>HeapBuffers</c> of <c>Core/Heap.slang</c>.
    /// </remarks>
    public const uint MaxBuffers = 16384;

    /// <summary>
    /// The most samplers the heap holds.
    /// </summary>
    /// <remarks>
    /// It is <c>HeapSamplers</c> of <c>Core/Heap.slang</c>.
    /// </remarks>
    public const uint MaxSamplers = 256;

    /// <summary>
    /// Mip levels each texture has room for in the storage arrays: level n of texture t is at t * this + n.
    /// </summary>
    /// <remarks>
    /// It is <c>LevelsPerTexture</c> of <c>Core/Heap.slang</c>.
    /// </remarks>
    public const uint LevelsPerTexture = 16;

    /// <summary>
    /// The sampled-image descriptors of the set: one array of 2D textures and one of 3D textures.
    /// </summary>
    public const uint MaxSampledImages = MaxTextures * 2;

    /// <summary>
    /// The storage-image descriptors of the set: one array of 2D levels and one of 3D levels.
    /// </summary>
    public const uint MaxStorageImages = MaxTextures * LevelsPerTexture * 2;

    /// <summary>
    /// The stages the push constants reach: every stage a pipeline here has.
    /// </summary>
    public const VkShaderStageFlags PushStages = VkShaderStageFlags.AllGraphics | VkShaderStageFlags.Compute;

    // The binding of each array, as Core/Heap.slang declares it.
    private const uint BufferBinding = 0;

    private const uint Texture2DBinding = 1;

    private const uint Texture3DBinding = 4;

    private const uint Storage2DBinding = 6;

    private const uint Storage3DBinding = 8;

    private const uint SamplerBinding = 10;

    private readonly VkDeviceApi _api;

    public VulkanHeap(VkDeviceApi api)
    {
        _api = api;
        uint levels = MaxTextures * LevelsPerTexture;
        Span<VkDescriptorSetLayoutBinding> bindings =
        [
            CreateBinding(BufferBinding, VkDescriptorType.StorageBuffer, MaxBuffers),
            CreateBinding(Texture2DBinding, VkDescriptorType.SampledImage, MaxTextures),
            CreateBinding(Texture3DBinding, VkDescriptorType.SampledImage, MaxTextures),
            CreateBinding(Storage2DBinding, VkDescriptorType.StorageImage, levels),
            CreateBinding(Storage3DBinding, VkDescriptorType.StorageImage, levels),
            CreateBinding(SamplerBinding, VkDescriptorType.Sampler, MaxSamplers),
        ];

        Span<VkDescriptorBindingFlags> flags = stackalloc VkDescriptorBindingFlags[bindings.Length];
        flags.Fill(
            VkDescriptorBindingFlags.UpdateAfterBind
                | VkDescriptorBindingFlags.PartiallyBound
                | VkDescriptorBindingFlags.UpdateUnusedWhilePending
        );
        VkDescriptorSetLayout heapLayout;
        fixed (VkDescriptorSetLayoutBinding* bindingsPointer = bindings)
        fixed (VkDescriptorBindingFlags* flagsPointer = flags)
        {
            VkDescriptorSetLayoutBindingFlagsCreateInfo flagsInfo = new()
            {
                bindingCount = (uint)bindings.Length,
                pBindingFlags = flagsPointer,
            };
            VkDescriptorSetLayoutCreateInfo layoutInfo = new()
            {
                pNext = &flagsInfo,
                flags = VkDescriptorSetLayoutCreateFlags.UpdateAfterBindPool,
                bindingCount = (uint)bindings.Length,
                pBindings = bindingsPointer,
            };
            _api.vkCreateDescriptorSetLayout(&layoutInfo, out heapLayout).ThrowIfFailed("the heap's layout");
        }

        Track(() => _api.vkDestroyDescriptorSetLayout(heapLayout));

        Span<VkDescriptorPoolSize> sizes =
        [
            new(VkDescriptorType.StorageBuffer, MaxBuffers),
            new(VkDescriptorType.SampledImage, MaxSampledImages),
            new(VkDescriptorType.StorageImage, MaxStorageImages),
            new(VkDescriptorType.Sampler, MaxSamplers),
        ];

        VkDescriptorPool pool;
        fixed (VkDescriptorPoolSize* sizesPointer = sizes)
        {
            VkDescriptorPoolCreateInfo poolInfo = new()
            {
                flags = VkDescriptorPoolCreateFlags.UpdateAfterBind,
                maxSets = 1,
                poolSizeCount = (uint)sizes.Length,
                pPoolSizes = sizesPointer,
            };
            _api.vkCreateDescriptorPool(&poolInfo, out pool).ThrowIfFailed("the heap's pool");
        }

        Track(() => _api.vkDestroyDescriptorPool(pool));

        VkDescriptorSetLayout layout = heapLayout;
        VkDescriptorSetAllocateInfo setInfo = new()
        {
            descriptorPool = pool,
            descriptorSetCount = 1,
            pSetLayouts = &layout,
        };
        VkDescriptorSet set;
        _api.vkAllocateDescriptorSets(&setInfo, &set).ThrowIfFailed("the heap's set");
        Set = set;

        VkPushConstantRange constants = new()
        {
            stageFlags = PushStages,
            offset = 0,
            size = ConstantsBytes,
        };
        VkPipelineLayoutCreateInfo pipelineLayoutInfo = new()
        {
            setLayoutCount = 1,
            pSetLayouts = &layout,
            pushConstantRangeCount = 1,
            pPushConstantRanges = &constants,
        };
        _api.vkCreatePipelineLayout(&pipelineLayoutInfo, out VkPipelineLayout pipelineLayout)
            .ThrowIfFailed("the pipeline layout");
        PipelineLayout = pipelineLayout;
        Track(() => _api.vkDestroyPipelineLayout(PipelineLayout));
    }

    /// <summary>
    /// Bytes of push constants: what <see cref="GpuConstants"/> holds.
    /// </summary>
    public static uint ConstantsBytes => (uint)sizeof(GpuConstants);

    public VkDescriptorSet Set { get; }

    /// <summary>
    /// The one layout every pipeline is built with: the heap's set and the push constants.
    /// </summary>
    public VkPipelineLayout PipelineLayout { get; }

    public void WriteBuffer(uint id, VkBuffer buffer, ulong bytes)
    {
        VkDescriptorBufferInfo info = new()
        {
            buffer = buffer,
            offset = 0,
            range = bytes,
        };
        VkWriteDescriptorSet write = new()
        {
            dstSet = Set,
            dstBinding = BufferBinding,
            dstArrayElement = id,
            descriptorCount = 1,
            descriptorType = VkDescriptorType.StorageBuffer,
            pBufferInfo = &info,
        };
        _api.vkUpdateDescriptorSets(1, &write, 0, null);
    }

    /// <summary>
    /// Puts a texture where its kind and format are read: its whole view in the sampled array of its kind, and each
    /// level's view in the storage array of its kind, when it can be written.
    /// </summary>
    public void WriteTexture(uint id, in TextureDescription description, VkImageView sampled, VkImageView[] levels)
    {
        bool is3D = description.Kind == TextureKind.Texture3D;
        uint sampledBinding = is3D ? Texture3DBinding : Texture2DBinding;
        uint storageBinding = is3D ? Storage3DBinding : Storage2DBinding;
        bool isSampled = description.Usage.HasFlag(TextureUsages.Sampled);
        bool isStorage = description.Usage.HasFlag(TextureUsages.Storage);
        int count = (isSampled ? 1 : 0) + (isStorage ? levels.Length : 0);
        if (count == 0)
            return;

        VkDescriptorImageInfo* infos = stackalloc VkDescriptorImageInfo[count];
        VkWriteDescriptorSet* writes = stackalloc VkWriteDescriptorSet[count];
        int written = 0;
        if (isSampled)
        {
            infos[written] = new VkDescriptorImageInfo
            {
                imageView = sampled,
                imageLayout = description.Format.IsDepth
                    ? VkImageLayout.DepthReadOnlyOptimal
                    : VkImageLayout.ShaderReadOnlyOptimal,
            };
            writes[written] = new VkWriteDescriptorSet
            {
                dstSet = Set,
                dstBinding = sampledBinding,
                dstArrayElement = id,
                descriptorCount = 1,
                descriptorType = VkDescriptorType.SampledImage,
                pImageInfo = &infos[written],
            };
            written++;
        }

        if (isStorage)
        {
            for (uint level = 0; level < levels.Length; level++)
            {
                infos[written] = new VkDescriptorImageInfo
                {
                    imageView = levels[level],
                    imageLayout = VkImageLayout.General,
                };
                writes[written] = new VkWriteDescriptorSet
                {
                    dstSet = Set,
                    dstBinding = storageBinding,
                    dstArrayElement = (id * LevelsPerTexture) + level,
                    descriptorCount = 1,
                    descriptorType = VkDescriptorType.StorageImage,
                    pImageInfo = &infos[written],
                };
                written++;
            }
        }

        _api.vkUpdateDescriptorSets((uint)written, writes, 0, null);
    }

    public void WriteSampler(uint id, VkSampler sampler)
    {
        VkDescriptorImageInfo info = new() { sampler = sampler };
        VkWriteDescriptorSet write = new()
        {
            dstSet = Set,
            dstBinding = SamplerBinding,
            dstArrayElement = id,
            descriptorCount = 1,
            descriptorType = VkDescriptorType.Sampler,
            pImageInfo = &info,
        };
        _api.vkUpdateDescriptorSets(1, &write, 0, null);
    }

    private static VkDescriptorSetLayoutBinding CreateBinding(uint binding, VkDescriptorType type, uint count) =>
        new()
        {
            binding = binding,
            descriptorType = type,
            descriptorCount = count,
            stageFlags = PushStages,
        };
}
