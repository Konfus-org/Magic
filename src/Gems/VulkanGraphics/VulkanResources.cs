using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Magic.Assets;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Utils;
using Vortice.Vulkan;
using static Magic.VulkanGraphics.Vma;
using static Magic.VulkanGraphics.VmaAllocationCreateFlagBits;
using static Magic.VulkanGraphics.VmaAllocatorCreateFlagBits;
using static Magic.VulkanGraphics.VmaMemoryUsage;
using static Vortice.Vulkan.Vulkan;

namespace Magic.VulkanGraphics;

/// <summary>
/// A buffer as Vulkan holds it: its memory, mapped when the CPU may touch it.
/// </summary>
internal sealed unsafe class VulkanBuffer
{
    public required VkBuffer Buffer { get; init; }

    /// <summary>
    /// Its place in a block of the memory allocator, which holds its size and its memory.
    /// </summary>
    public required VmaAllocation_T* Allocation { get; init; }

    public required BufferDescription Description { get; init; }

    /// <summary>
    /// Where the CPU reads or writes it; null for device memory.
    /// </summary>
    public byte* Mapped { get; init; }

    /// <summary>
    /// Its device address, for work that reads it by address; 0 when none.
    /// </summary>
    public ulong Address { get; init; }

    /// <summary>
    /// What the last pass that used it used it as, which the next one's barrier moves from.
    /// </summary>
    public GpuAccess Access { get; set; }
}

/// <summary>
/// The memory that the allocator holds, by the kind of heap, as <see cref="VulkanResources.GetMemory"/> gives it.
/// </summary>
/// <param name="DeviceBytes">The bytes of the blocks in device-local heaps: VRAM, free space in the blocks included.</param>
/// <param name="HostBytes">The bytes of the blocks in the other heaps, which are system RAM.</param>
/// <param name="Blocks">The count of blocks in all heaps. Each block is one <c>vkAllocateMemory</c> not yet freed.</param>
/// <param name="DriverUsageBytes">
/// The device-local bytes that the process holds, as the driver says: the resources, the window's images and the
/// driver's own memory. Null when the device does not have <c>VK_EXT_memory_budget</c>.
/// </param>
/// <param name="DriverBudgetBytes">
/// The device-local bytes that the driver lets the process hold before it moves memory to system RAM. Null when the
/// device does not have <c>VK_EXT_memory_budget</c>.
/// </param>
internal readonly record struct GpuMemory(
    long DeviceBytes,
    long HostBytes,
    int Blocks,
    long? DriverUsageBytes,
    long? DriverBudgetBytes
);

/// <summary>
/// An acceleration structure as Vulkan holds it: the structure in its buffer, the scratch its builds use, what it is
/// built over, and its address.
/// </summary>
internal sealed unsafe class VulkanAcceleration
{
    public required VkAccelerationStructureKHR Handle { get; init; }

    public required VulkanBuffer Buffer { get; init; }

    /// <summary>
    /// None for a compacted copy, which is built already and is not built again.
    /// </summary>
    public required VulkanBuffer? Scratch { get; init; }

    public required VkAccelerationStructureTypeKHR Type { get; init; }

    /// <summary>
    /// The name it was asked for under, which its compacted copy takes.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The geometries built over: a bottom-level structure's triangles, or a top-level one's instances.
    /// </summary>
    public required VkAccelerationStructureGeometryKHR[] Geometries { get; init; }

    public required uint[] PrimitiveCounts { get; init; }

    public required ulong Address { get; init; }

    /// <summary>
    /// Gets the build flags for a structure of <paramref name="type"/>: fast tracing, and compaction for a bottom-level
    /// structure.
    /// </summary>
    public static VkBuildAccelerationStructureFlagsKHR GetBuildFlags(VkAccelerationStructureTypeKHR type) =>
        type == VkAccelerationStructureTypeKHR.BottomLevel
            ? VkBuildAccelerationStructureFlagsKHR.PreferFastTrace
                | VkBuildAccelerationStructureFlagsKHR.AllowCompaction
            : VkBuildAccelerationStructureFlagsKHR.PreferFastTrace;
}

/// <summary>
/// A texture as Vulkan holds it: the image, its views, and the access that each level was last used as.
/// </summary>
/// <remarks>
/// It has a view of the whole texture for sampling, and a view of each level for writing and drawing into. The layout
/// of each level follows its access, and the barriers change it.
/// </remarks>
internal sealed unsafe class VulkanTexture
{
    public required VkImage Image { get; init; }

    /// <summary>
    /// Its place in a block of the memory allocator. Null for a window's image, whose memory is the swapchain's, and
    /// for a transient texture, whose memory is the transient block's.
    /// </summary>
    public required VmaAllocation_T* Allocation { get; init; }

    public required TextureDescription Description { get; init; }

    /// <summary>
    /// Null for a texture only copied, which has no views.
    /// </summary>
    public VkImageView View { get; set; }

    public required VkImageView[] LevelViews { get; init; }

    public required GpuAccess[] Accesses { get; init; }

    /// <summary>
    /// What a first use, from <see cref="GpuAccess.None"/>, waits for: the last uses of the transient textures that
    /// held the same memory earlier in the frame. None for a texture that shares no memory.
    /// </summary>
    public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) AliasWait { get; set; } =
        (VkPipelineStageFlags2.TopOfPipe, VkAccessFlags2.None);

    public bool IsWindow { get; init; }
}

/// <summary>
/// One allocation of the memory allocator that transient textures share, each at its own offset.
/// </summary>
internal sealed unsafe class VulkanMemoryBlock
{
    public required VmaAllocation_T* Allocation { get; init; }

    public required ulong Bytes { get; init; }

    /// <summary>
    /// The memory type that the allocator put the block in.
    /// </summary>
    public required uint MemoryType { get; init; }
}

internal sealed class VulkanPipeline
{
    public required VkPipeline Pipeline { get; init; }

    public required VkPipelineBindPoint BindPoint { get; init; }

    /// <summary>
    /// A bound shader's own layout and its sets' layouts; none for every other pipeline, which binds the heap's layout.
    /// </summary>
    public VkPipelineLayout Layout { get; init; }

    public VkDescriptorSetLayout[] SetLayouts { get; init; } = [];
}

/// <summary>
/// Holds resources of one kind by the ids of their handles, at most <paramref name="capacity"/>; id 0 is never taken.
/// </summary>
/// <remarks>
/// The id of a removed resource stays taken until it is released, because the frames in flight can still name it.
/// </remarks>
internal sealed class Slots<T>(uint capacity)
{
    private readonly List<T?> _items = [default];
    private readonly Stack<uint> _free = new();

    /// <summary>
    /// Every resource held.
    /// </summary>
    public IEnumerable<T> Items => _items.OfType<T>();

    public T? this[uint id] => id < _items.Count ? _items[(int)id] : default;

    public bool TryAdd(T item, out uint id)
    {
        if (_free.TryPop(out id))
        {
            _items[(int)id] = item;

            return true;
        }

        if (_items.Count >= capacity)
            return false;

        id = (uint)_items.Count;
        _items.Add(item);

        return true;
    }

    /// <summary>
    /// Takes the resource out and hands it back, its id still taken; null when there is none.
    /// </summary>
    public T? Remove(uint id)
    {
        T? item = this[id];
        if (item is not null)
            _items[(int)id] = default;

        return item;
    }

    /// <summary>
    /// Lets a removed resource's id be taken again.
    /// </summary>
    public void Release(uint id) => _free.Push(id);

    /// <summary>
    /// Puts <paramref name="item"/> under the taken <paramref name="id"/>, in place of the resource there.
    /// </summary>
    public void Replace(uint id, T item) => _items[(int)id] = item;
}

/// <summary>
/// Makes, holds and frees every resource of the heap, by the id of its handle.
/// </summary>
/// <remarks>
/// A freed resource goes to the frame's trash, and is destroyed after the frames in flight are done with it. Its id
/// waits as long. The memory of each buffer and texture comes from AMD's Vulkan Memory Allocator: a TLSF allocator
/// over large blocks of each memory type. It gives an empty block back to the driver, but keeps one of each type.
/// </remarks>
internal sealed unsafe class VulkanResources(VulkanDevice device, VulkanHeap heap, VulkanPipelineCache pipelineCache)
    : Disposable
{
    private const float LodClampNone = 1000;

    private readonly VmaAllocator_T* _allocator = CreateAllocator(device);

    /// <summary>
    /// The count of <see cref="FetchBudget"/> calls, which the allocator takes as its frame index.
    /// </summary>
    private uint _budgetFetches;

    public Slots<VulkanBuffer> Buffers { get; } = new(VulkanHeap.Buffers);

    public Slots<VulkanTexture> Textures { get; } = new(VulkanHeap.Textures);

    public Slots<VkSampler?> Samplers { get; } = new(VulkanHeap.Samplers);

    public Slots<VulkanPipeline> Pipelines { get; } = new(uint.MaxValue);

    public Slots<VulkanAcceleration> Accelerations { get; } = new(VulkanHeap.Accelerations);

    /// <summary>
    /// Gets the memory that the allocator holds now, by the kind of heap that it is in.
    /// </summary>
    /// <remarks>
    /// A heap with <c>VK_MEMORY_HEAP_DEVICE_LOCAL_BIT</c> is VRAM. The other heaps are system RAM that the GPU can
    /// read, such as host staging. On most GPUs with unified memory, each heap is device-local. Thus all of their
    /// memory is VRAM, and the host bytes are 0. Some, such as AMD's APUs, also have a heap of system RAM. The driver's usage and budget are there only when the device has
    /// <c>VK_EXT_memory_budget</c>. They are from the last <see cref="FetchBudget"/>, plus the allocator's changes
    /// since then.
    /// </remarks>
    public GpuMemory GetMemory()
    {
        VmaBudget* budgets = stackalloc VmaBudget[(int)VK_MAX_MEMORY_HEAPS];
        vmaGetHeapBudgets(_allocator, budgets);
        long deviceBytes = 0;
        long hostBytes = 0;
        int blocks = 0;
        long driverUsage = 0;
        long driverBudget = 0;
        for (int i = 0; i < device.Memory.memoryHeapCount; i++)
        {
            long blockBytes = (long)budgets[i].statistics.blockBytes;
            blocks += (int)budgets[i].statistics.blockCount;
            if (device.Memory.memoryHeaps[i].flags.HasFlag(VkMemoryHeapFlags.DeviceLocal))
            {
                deviceBytes += blockBytes;
                driverUsage += (long)budgets[i].usage;
                driverBudget += (long)budgets[i].budget;
            }
            else
            {
                hostBytes += blockBytes;
            }
        }

        bool hasDriver = device.HasMemoryBudget;

        return new GpuMemory(
            deviceBytes,
            hostBytes,
            blocks,
            hasDriver ? driverUsage : null,
            hasDriver ? driverBudget : null
        );
    }

    /// <summary>
    /// Asks the driver again for the usage and the budget of each heap, which <see cref="GetMemory"/> gives.
    /// </summary>
    /// <remarks>
    /// Without it, the allocator asks the driver again only when it is next asked after 30 allocations and frees. It
    /// is one driver call. It
    /// does nothing when the device does not have <c>VK_EXT_memory_budget</c>.
    /// </remarks>
    public void FetchBudget()
    {
        if (device.HasMemoryBudget)
            vmaSetCurrentFrameIndex(_allocator, ++_budgetFetches);
    }

    /// <summary>
    /// Gets the bytes that the resources of each name hold, from the allocator's map of its blocks.
    /// </summary>
    /// <remarks>It walks every allocation, so a query calls it, never a frame.</remarks>
    public Dictionary<string, long> GetMemoryByName()
    {
        byte* map;
        vmaBuildStatsString(_allocator, &map, 1);
        try
        {
            // Each allocation in the map is an object whose Size comes before its Name. A free range has no name.
            Dictionary<string, long> bytesByName = [];
            Utf8JsonReader reader = new(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(map));
            long size = 0;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                if (reader.ValueTextEquals("Size"u8))
                {
                    reader.Read();
                    size = reader.GetInt64();
                }
                else if (reader.ValueTextEquals("Name"u8))
                {
                    reader.Read();
                    CollectionsMarshal.GetValueRefOrAddDefault(
                        bytesByName,
                        reader.GetString() ?? string.Empty,
                        out _
                    ) += size;
                }
            }

            return bytesByName;
        }
        finally
        {
            vmaFreeStatsString(_allocator, map);
        }
    }

    /// <summary>
    /// Creates a bottom-level acceleration structure over triangles in the heap's buffers, and puts it in the heap for
    /// the recorder to build.
    /// </summary>
    public Result<GpuAcceleration> CreateAcceleration(in BottomLevelDescription description)
    {
        if (description.Geometries.IsDefaultOrEmpty)
            return Result.Failure("an acceleration structure over no geometry cannot be made.");

        VkAccelerationStructureGeometryKHR[] geometries = new VkAccelerationStructureGeometryKHR[
            description.Geometries.Length
        ];
        uint[] counts = new uint[description.Geometries.Length];
        for (int i = 0; i < geometries.Length; i++)
        {
            TriangleGeometry triangles = description.Geometries[i];
            if (Buffers[triangles.Vertices.Id] is not { } vertices || Buffers[triangles.Indices.Id] is not { } indices)
                return Result.Failure("an acceleration structure's buffers are gone.");

            geometries[i] = new VkAccelerationStructureGeometryKHR
            {
                geometryType = VkGeometryTypeKHR.Triangles,
                flags = VkGeometryFlagsKHR.Opaque | VkGeometryFlagsKHR.NoDuplicateAnyHitInvocation,
                geometry = new VkAccelerationStructureGeometryDataKHR
                {
                    triangles = new VkAccelerationStructureGeometryTrianglesDataKHR
                    {
                        vertexFormat = VkFormat.R32G32B32Sfloat,
                        vertexData = new VkDeviceOrHostAddressConstKHR
                        {
                            deviceAddress = vertices.Address + triangles.VertexOffset,
                        },
                        vertexStride = triangles.VertexStride,
                        maxVertex = triangles.VertexCount - 1,
                        indexType = VkIndexType.Uint32,
                        indexData = new VkDeviceOrHostAddressConstKHR
                        {
                            deviceAddress = indices.Address + triangles.IndexOffset,
                        },
                    },
                },
            };
            counts[i] = triangles.TriangleCount;
        }

        return CreateAcceleration(VkAccelerationStructureTypeKHR.BottomLevel, geometries, counts, description.Name);
    }

    /// <summary>
    /// Creates a top-level acceleration structure over the instances in a buffer, and puts it in the heap for the
    /// recorder to build.
    /// </summary>
    /// <remarks>
    /// It is sized for the most instances that it can hold.
    /// </remarks>
    public Result<GpuAcceleration> CreateAcceleration(in TopLevelDescription description)
    {
        if (description.MaxInstances <= 0)
            return Result.Failure("an acceleration structure over no instances cannot be made.");

        if (Buffers[description.Instances.Id] is not { } instances)
            return Result.Failure("an acceleration structure's instance buffer is gone.");

        VkAccelerationStructureGeometryKHR[] geometries =
        [
            new()
            {
                geometryType = VkGeometryTypeKHR.Instances,
                geometry = new VkAccelerationStructureGeometryDataKHR
                {
                    instances = new VkAccelerationStructureGeometryInstancesDataKHR
                    {
                        arrayOfPointers = false,
                        data = new VkDeviceOrHostAddressConstKHR { deviceAddress = instances.Address },
                    },
                },
            },
        ];

        return CreateAcceleration(
            VkAccelerationStructureTypeKHR.TopLevel,
            geometries,
            [(uint)description.MaxInstances],
            description.Name
        );
    }

    public Result<GpuBuffer> CreateBuffer(in BufferDescription description)
    {
        if (description.Bytes <= 0)
            return Result.Failure($"a buffer of {description.Bytes} bytes cannot be made.");

        Result<VulkanBuffer> made = CreateVulkanBuffer(description);
        if (!made.Ok)
            return Result.Failure(made.Error);

        if (!Buffers.TryAdd(made.Value, out uint id))
        {
            Free(made.Value);

            return Result.Failure($"the heap holds its {VulkanHeap.Buffers} buffers already.");
        }

        if (description.Usage.HasFlag(BufferUsages.Storage))
            heap.WriteBuffer(id, made.Value.Buffer, (ulong)description.Bytes);

        Name(VkObjectType.Buffer, made.Value.Buffer.Handle, description.Name);

        return Result.Success(new GpuBuffer(id));
    }

    public Result<GpuTexture> CreateTexture(in TextureDescription description)
    {
        if (description.Width <= 0 || description.Height <= 0 || description.Levels <= 0)
            return Result.Failure($"a texture of {description.Width} by {description.Height} cannot be made.");

        if (description.Levels > VulkanHeap.LevelsPerTexture)
            return Result.Failure($"a texture has at most {VulkanHeap.LevelsPerTexture} levels.");

        Result<VulkanTexture> made = CreateVulkanTexture(description);
        if (!made.Ok)
            return Result.Failure(made.Error);

        if (!Textures.TryAdd(made.Value, out uint id))
        {
            Free(made.Value);

            return Result.Failure($"the heap holds its {VulkanHeap.Textures} textures already.");
        }

        heap.WriteTexture(id, description, made.Value.View, made.Value.LevelViews);
        Name(VkObjectType.Image, made.Value.Image.Handle, description.Name);

        return Result.Success(new GpuTexture(id));
    }

    /// <summary>
    /// Adds a window's image as a texture of the heap, which is drawn into and copied to, but never sampled.
    /// </summary>
    public Result<GpuTexture> AddWindowTexture(VkImage image, in TextureDescription description)
    {
        Result<VkImageView> view = CreateView(image, description, 0, description.Levels);
        if (!view.Ok)
            return Result.Failure(view.Error);

        VulkanTexture texture = new()
        {
            Image = image,
            Allocation = null,
            Description = description,
            View = view.Value,
            LevelViews = [view.Value],
            Accesses = [GpuAccess.None],
            IsWindow = true,
        };
        if (!Textures.TryAdd(texture, out uint id))
        {
            Free(texture);

            return Result.Failure($"the heap holds its {VulkanHeap.Textures} textures already.");
        }

        return Result.Success(new GpuTexture(id));
    }

    public Result<GpuSampler> CreateSampler(in SamplerDescription description)
    {
        VkFilter filter = description.Filter.ToVulkan();
        VkSamplerAddressMode wrap = description.Wrap.ToVulkan();
        VkSamplerCreateInfo createInfo = new()
        {
            magFilter = filter,
            minFilter = filter,
            mipmapMode =
                description.MipFilter == TextureFilter.Linear
                    ? VkSamplerMipmapMode.Linear
                    : VkSamplerMipmapMode.Nearest,
            addressModeU = wrap,
            addressModeV = wrap,
            addressModeW = wrap,
            anisotropyEnable = description.Anisotropy > 1,
            maxAnisotropy = Math.Clamp(description.Anisotropy, 1, 16),
            minLod = 0,
            maxLod = LodClampNone,
        };
        VkResult result = device.Api.vkCreateSampler(&createInfo, out VkSampler sampler);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not make a sampler: {result}.");

        if (!Samplers.TryAdd(sampler, out uint id))
        {
            device.Api.vkDestroySampler(sampler);

            return Result.Failure($"the heap holds its {VulkanHeap.Samplers} samplers already.");
        }

        heap.WriteSampler(id, sampler);

        return Result.Success(new GpuSampler(id));
    }

    public Result<GpuPipeline> CreatePipeline(in ComputePipelineDescription description)
    {
        Result<VkShaderModule> module = CreateModule(description.Spirv);
        if (!module.Ok)
            return Result.Failure(module.Error);

        using NativeStrings entry = new([description.EntryPoint]);
        VkComputePipelineCreateInfo createInfo = new()
        {
            stage = new VkPipelineShaderStageCreateInfo
            {
                stage = VkShaderStageFlags.Compute,
                module = module.Value,
                pName = entry.Pointers[0],
            },
            layout = heap.PipelineLayout,
        };
        VkPipeline pipeline;
        long buildStart = Stopwatch.GetTimestamp();
        VkResult result = device.Api.vkCreateComputePipelines(pipelineCache.Handle, 1, &createInfo, &pipeline);
        pipelineCache.RecordBuild(buildStart, "compute");
        device.Api.vkDestroyShaderModule(module.Value);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not build the compute pipeline {description.Name}: {result}.");

        Name(VkObjectType.Pipeline, pipeline.Handle, description.Name);

        return AddPipeline(pipeline, VkPipelineBindPoint.Compute);
    }

    /// <summary>
    /// Builds a bound shader's pipeline with a layout of its own: a set for each set its bindings name, up to the
    /// highest.
    /// </summary>
    public Result<GpuPipeline> CreatePipeline(in BoundShader shader)
    {
        Result<VkShaderModule> module = CreateModule(shader.Spirv);
        if (!module.Ok)
            return Result.Failure(module.Error);

        uint sets = shader.Bindings.Max(binding => binding.Set) + 1;
        VkDescriptorSetLayout[] setLayouts = new VkDescriptorSetLayout[sets];
        for (uint set = 0; set < sets; set++)
        {
            VkDescriptorSetLayoutBinding[] bindings =
            [
                .. shader
                    .Bindings.Where(binding => binding.Set == set)
                    .Select(binding => new VkDescriptorSetLayoutBinding
                    {
                        binding = binding.Slot,
                        descriptorType = binding.Kind.ToVulkan(),
                        descriptorCount = 1,
                        stageFlags = VkShaderStageFlags.Compute,
                    }),
            ];
            fixed (VkDescriptorSetLayoutBinding* bindingsPointer = bindings)
            {
                VkDescriptorSetLayoutCreateInfo layoutInfo = new()
                {
                    bindingCount = (uint)bindings.Length,
                    pBindings = bindingsPointer,
                };
                device
                    .Api.vkCreateDescriptorSetLayout(&layoutInfo, out setLayouts[set])
                    .ThrowIfFailed("a bound shader's set layout");
            }
        }

        VkPipelineLayout layout;
        fixed (VkDescriptorSetLayout* setLayoutsPointer = setLayouts)
        {
            VkPipelineLayoutCreateInfo layoutInfo = new() { setLayoutCount = sets, pSetLayouts = setLayoutsPointer };
            device.Api.vkCreatePipelineLayout(&layoutInfo, out layout).ThrowIfFailed("a bound shader's layout");
        }

        using NativeStrings entry = new([shader.EntryPoint]);
        VkComputePipelineCreateInfo createInfo = new()
        {
            stage = new VkPipelineShaderStageCreateInfo
            {
                stage = VkShaderStageFlags.Compute,
                module = module.Value,
                pName = entry.Pointers[0],
            },
            layout = layout,
        };
        VkPipeline pipeline;
        long buildStart = Stopwatch.GetTimestamp();
        VkResult result = device.Api.vkCreateComputePipelines(pipelineCache.Handle, 1, &createInfo, &pipeline);
        pipelineCache.RecordBuild(buildStart, "bound");
        device.Api.vkDestroyShaderModule(module.Value);
        VulkanPipeline made = new()
        {
            Pipeline = pipeline,
            BindPoint = VkPipelineBindPoint.Compute,
            Layout = layout,
            SetLayouts = setLayouts,
        };
        if (result == VkResult.Success && Pipelines.TryAdd(made, out uint id))
            return Result.Success(new GpuPipeline(id));

        device.Api.vkDestroyPipeline(pipeline);
        device.Api.vkDestroyPipelineLayout(layout);
        foreach (VkDescriptorSetLayout setLayout in setLayouts)
        {
            device.Api.vkDestroyDescriptorSetLayout(setLayout);
        }

        return Result.Failure($"Vulkan could not build the bound pipeline {shader.EntryPoint}: {result}.");
    }

    public Result<GpuPipeline> CreatePipeline(in GraphicsPipelineDescription description)
    {
        Result<VkShaderModule> vertex = CreateModule(description.VertexSpirv);
        if (!vertex.Ok)
            return Result.Failure(vertex.Error);

        Result<VkShaderModule> pixel = CreateModule(description.PixelSpirv);
        if (!pixel.Ok)
        {
            device.Api.vkDestroyShaderModule(vertex.Value);

            return Result.Failure(pixel.Error);
        }

        using NativeStrings entries = new([description.VertexEntryPoint, description.PixelEntryPoint]);
        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo
        {
            stage = VkShaderStageFlags.Vertex,
            module = vertex.Value,
            pName = entries.Pointers[0],
        };
        stages[1] = new VkPipelineShaderStageCreateInfo
        {
            stage = VkShaderStageFlags.Fragment,
            module = pixel.Value,
            pName = entries.Pointers[1],
        };

        int colorCount = description.ColorFormats.Length;
        VkFormat* colorFormats = stackalloc VkFormat[Math.Max(1, colorCount)];
        VkPipelineColorBlendAttachmentState* blends =
            stackalloc VkPipelineColorBlendAttachmentState[Math.Max(1, colorCount)];
        for (int i = 0; i < colorCount; i++)
        {
            colorFormats[i] = description.ColorFormats[i].ToVulkan();
            blends[i] = description.Blend.ToBlendState();
        }

        VkPipelineRenderingCreateInfo rendering = new()
        {
            colorAttachmentCount = (uint)colorCount,
            pColorAttachmentFormats = colorFormats,
            depthAttachmentFormat = description.DepthFormat.ToVulkan(),
        };
        VkPipelineVertexInputStateCreateInfo vertexInput = new();
        VkPipelineInputAssemblyStateCreateInfo assembly = new(VkPrimitiveTopology.TriangleList, false);
        VkPipelineViewportStateCreateInfo viewport = new(1, 1);
        VkPipelineRasterizationStateCreateInfo rasterization = new(
            description.Cull.ToVulkan(),
            VkPolygonMode.Fill,
            VkFrontFace.Clockwise
        )
        {
            depthClampEnable = description.DepthClamp,
        };
        VkPipelineMultisampleStateCreateInfo multisample = new(VkSampleCountFlags.Count1);
        // Depth is reversed, so nearer is greater.
        VkPipelineDepthStencilStateCreateInfo depth = new(
            description.Depth != DepthMode.None,
            description.Depth is DepthMode.TestAndWrite or DepthMode.Always,
            description.Depth == DepthMode.Always ? VkCompareOp.Always : VkCompareOp.GreaterOrEqual
        );
        VkPipelineColorBlendStateCreateInfo blend = new((uint)colorCount, blends);
        VkDynamicState* dynamicStates = stackalloc VkDynamicState[2]
        {
            VkDynamicState.Viewport,
            VkDynamicState.Scissor,
        };
        VkPipelineDynamicStateCreateInfo dynamic = new() { dynamicStateCount = 2, pDynamicStates = dynamicStates };
        VkGraphicsPipelineCreateInfo createInfo = new()
        {
            pNext = &rendering,
            stageCount = 2,
            pStages = stages,
            pVertexInputState = &vertexInput,
            pInputAssemblyState = &assembly,
            pViewportState = &viewport,
            pRasterizationState = &rasterization,
            pMultisampleState = &multisample,
            pDepthStencilState = &depth,
            pColorBlendState = &blend,
            pDynamicState = &dynamic,
            layout = heap.PipelineLayout,
        };
        VkPipeline pipeline;
        long buildStart = Stopwatch.GetTimestamp();
        VkResult result = device.Api.vkCreateGraphicsPipelines(pipelineCache.Handle, 1, &createInfo, &pipeline);
        pipelineCache.RecordBuild(buildStart, "graphics");
        device.Api.vkDestroyShaderModule(vertex.Value);
        device.Api.vkDestroyShaderModule(pixel.Value);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not build the graphics pipeline {description.Name}: {result}.");

        Name(VkObjectType.Pipeline, pipeline.Handle, description.Name);

        return AddPipeline(pipeline, VkPipelineBindPoint.Graphics);
    }

    /// <summary>
    /// Frees what a frame threw away after no frame uses it, and lets its id be taken again.
    /// </summary>
    /// <remarks>
    /// A buffer can still be in the heap under that id, such as a staging ring that grew. It leaves the heap now.
    /// </remarks>
    public void Free(VulkanFrames.Trash trash)
    {
        switch (trash.Resource)
        {
            case VulkanBuffer buffer:
                if (ReferenceEquals(Buffers[trash.Id], buffer))
                    Buffers.Remove(trash.Id);

                Free(buffer);
                Buffers.Release(trash.Id);
                break;
            case VulkanTexture texture:
                Free(texture);
                Textures.Release(trash.Id);
                break;
            case VkSampler sampler:
                device.Api.vkDestroySampler(sampler);
                Samplers.Release(trash.Id);
                break;
            case VulkanPipeline pipeline:
                Free(pipeline);
                Pipelines.Release(trash.Id);
                break;
            case VulkanAcceleration acceleration:
                Free(acceleration);
                Accelerations.Release(trash.Id);
                break;
            default:
                throw new ArgumentException($"{trash.Resource} is not a resource of the heap.", nameof(trash));
        }
    }

    /// <summary>
    /// Records into <paramref name="cmd"/> a copy of a built bottom-level structure at its compacted size
    /// <paramref name="bytes"/>, and puts the copy in the heap with no scratch.
    /// </summary>
    /// <remarks>
    /// The build's barrier, in the frame that built it, made the build visible to the copy. The next build that reads
    /// the copy waits for every command before it.
    /// </remarks>
    public Result<GpuAcceleration> Compact(VkCommandBuffer cmd, VulkanAcceleration built, ulong bytes)
    {
        Result<VulkanBuffer> buffer = CreateVulkanBuffer(
            new BufferDescription(built.Name, (long)bytes, BufferUsages.Acceleration)
        );
        if (!buffer.Ok)
            return Result.Failure($"{built.Name} was not compacted: {buffer.Error}");

        Result<GpuAcceleration> compacted = AddAcceleration(
            built.Type,
            buffer.Value,
            null,
            built.Geometries,
            built.PrimitiveCounts,
            built.Name
        );
        if (!compacted.Ok || Accelerations[compacted.Value.Id] is not { } into)
            return compacted;

        VkCopyAccelerationStructureInfoKHR copy = new()
        {
            src = built.Handle,
            dst = into.Handle,
            mode = VkCopyAccelerationStructureModeKHR.Compact,
        };
        device.Api.vkCmdCopyAccelerationStructureKHR(cmd, &copy);

        return compacted;
    }

    /// <summary>
    /// Gets the memory that a texture of <paramref name="description"/> needs, with no image made.
    /// </summary>
    public VkMemoryRequirements GetImageRequirements(in TextureDescription description)
    {
        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VkDeviceImageMemoryRequirements info = new() { pCreateInfo = &createInfo };
        VkMemoryRequirements2 requirements = new();
        device.Api.vkGetDeviceImageMemoryRequirements(&info, &requirements);

        return requirements.memoryRequirements;
    }

    /// <summary>
    /// Allocates one block of device memory that meets <paramref name="requirements"/>, in an allocation of its own,
    /// for textures that share it.
    /// </summary>
    public Result<VulkanMemoryBlock> AllocateBlock(in VkMemoryRequirements requirements, string name)
    {
        // VMA's AUTO usages need the create info of a buffer or an image, which memory alone does not have: the block
        // asks for device-local memory by its flags.
        VmaAllocationCreateInfo allocationInfo = new()
        {
            usage = VMA_MEMORY_USAGE_UNKNOWN,
            requiredFlags = (uint)VkMemoryPropertyFlags.DeviceLocal,
            flags = (uint)VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT,
        };
        VkMemoryRequirements asked = requirements;
        VmaAllocation_T* allocation;
        VmaAllocationInfo info;
        VkResult result = vmaAllocateMemory(_allocator, &asked, &allocationInfo, &allocation, &info);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not allocate {requirements.size} bytes for {name}: {result}.");

        NameAllocation(allocation, name);

        return Result.Success(
            new VulkanMemoryBlock
            {
                Allocation = allocation,
                Bytes = requirements.size,
                MemoryType = info.memoryType,
            }
        );
    }

    /// <summary>
    /// Makes a texture of <paramref name="description"/> in <paramref name="block"/> at <paramref name="offset"/>, with
    /// its views. The block keeps the memory, so the texture frees only its image and views.
    /// </summary>
    public Result<VulkanTexture> CreateAliasingTexture(
        VulkanMemoryBlock block,
        ulong offset,
        in TextureDescription description
    )
    {
        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VkImage image;
        VkResult result = vmaCreateAliasingImage2(_allocator, block.Allocation, offset, &createInfo, &image);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not place the texture {description.Name}: {result}.");

        Name(VkObjectType.Image, image.Handle, description.Name);

        return AddViews(image, null, description);
    }

    /// <summary>
    /// Frees a texture at once. Call it only for a texture that no frame in flight uses.
    /// </summary>
    public void FreeNow(VulkanTexture texture) => Free(texture);

    /// <summary>
    /// Frees a block of memory at once. Call it only for a block that no frame in flight uses, such as when the GPU is
    /// idle.
    /// </summary>
    public void FreeBlock(VulkanMemoryBlock block) => vmaFreeMemory(_allocator, block.Allocation);

    // Not tracked: buffers, textures, samplers, acceleration structures, then pipelines.
    protected override void Dispose(bool disposing)
    {
        if (IsDisposed)
            return;

        // Every resource still alive, whatever frame used it: the device is idle by now.
        foreach (VulkanBuffer buffer in Buffers.Items)
        {
            Free(buffer);
        }

        foreach (VulkanTexture texture in Textures.Items)
        {
            Free(texture);
        }

        foreach (VkSampler? sampler in Samplers.Items)
        {
            device.Api.vkDestroySampler(sampler ?? VkSampler.Null);
        }

        foreach (VulkanAcceleration acceleration in Accelerations.Items)
        {
            Free(acceleration);
        }

        foreach (VulkanPipeline pipeline in Pipelines.Items)
        {
            Free(pipeline);
        }

        vmaDestroyAllocator(_allocator);
        base.Dispose(disposing);
    }

    /// <summary>
    /// Creates the memory allocator over the device, which finds the Vulkan functions through the loader.
    /// </summary>
    private static VmaAllocator_T* CreateAllocator(VulkanDevice device)
    {
        VmaVulkanFunctions functions = new()
        {
            vkGetInstanceProcAddr = vkGetInstanceProcAddr_ptr,
            vkGetDeviceProcAddr = vkGetInstanceProcAddr(device.Instance, "vkGetDeviceProcAddr"u8).Value,
        };
        // Buffers are read by address, and the driver's budget is the one usage that counts the driver's own memory.
        VmaAllocatorCreateFlagBits flags = VMA_ALLOCATOR_CREATE_BUFFER_DEVICE_ADDRESS_BIT;
        if (device.HasMemoryBudget)
            flags |= VMA_ALLOCATOR_CREATE_EXT_MEMORY_BUDGET_BIT;

        VmaAllocatorCreateInfo createInfo = new()
        {
            flags = (uint)flags,
            physicalDevice = device.PhysicalDevice,
            device = device.Device,
            pVulkanFunctions = &functions,
            instance = device.Instance,
            vulkanApiVersion = VkVersion.Version_1_3,
            // Smaller than VMA's 256 MiB, so the free space of a block and the empty block it keeps hold less memory.
            preferredLargeHeapBlockSize = 64 * 1024 * 1024,
        };
        VmaAllocator_T* allocator;
        vmaCreateAllocator(&createInfo, &allocator).ThrowIfFailed("the memory allocator");

        return allocator;
    }

    private static VkImageCreateInfo CreateImageInfo(in TextureDescription description) =>
        new()
        {
            imageType = description.Kind.ToImageType(),
            format = description.Format.ToVulkan(),
            extent = new VkExtent3D(
                (uint)description.Width,
                (uint)description.Height,
                (uint)(description.Kind == TextureKind.Texture3D ? description.Depth : 1)
            ),
            mipLevels = (uint)description.Levels,
            arrayLayers = 1,
            samples = VkSampleCountFlags.Count1,
            tiling = VkImageTiling.Optimal,
            usage = description.Usage.ToVulkan(),
            sharingMode = VkSharingMode.Exclusive,
            initialLayout = VkImageLayout.Undefined,
        };

    /// <summary>
    /// Creates a buffer in a block of the allocator, at an address that is a multiple of <paramref name="alignment"/>
    /// too when it is not 0.
    /// </summary>
    private Result<VulkanBuffer> CreateVulkanBuffer(in BufferDescription description, ulong alignment = 0)
    {
        VkBufferCreateInfo createInfo = new()
        {
            size = (ulong)description.Bytes,
            usage = description.Usage.ToVulkan(device.Features.HasRayQuery),
            sharingMode = VkSharingMode.Exclusive,
        };
        // Host memory stays coherent, so nothing is flushed or invalidated. A readback prefers memory the CPU caches,
        // as the CPU reads it at random.
        bool isReadback = description.Usage.HasFlag(BufferUsages.Readback);
        bool isHost = isReadback || description.Usage.HasFlag(BufferUsages.Upload);
        VmaAllocationCreateFlagBits flags =
            isReadback ? VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT
            : isHost ? VMA_ALLOCATION_CREATE_HOST_ACCESS_SEQUENTIAL_WRITE_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT
            : 0;
        VmaAllocationCreateInfo allocationInfo = new()
        {
            flags = (uint)flags,
            usage = VMA_MEMORY_USAGE_AUTO,
            requiredFlags = (uint)(isHost ? VkMemoryPropertyFlags.HostVisible | VkMemoryPropertyFlags.HostCoherent : 0),
            preferredFlags = (uint)(isReadback ? VkMemoryPropertyFlags.HostCached : 0),
            minAlignment = alignment,
        };
        VkBuffer buffer;
        VmaAllocation_T* allocation;
        VmaAllocationInfo info;
        VkResult result = vmaCreateBuffer(_allocator, &createInfo, &allocationInfo, &buffer, &allocation, &info);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not make a buffer of {description.Bytes} bytes: {result}.");

        NameAllocation(allocation, description.Name);
        ulong address = 0;
        if (description.Usage.HasFlag(BufferUsages.Storage) || description.Usage.HasFlag(BufferUsages.Acceleration))
        {
            VkBufferDeviceAddressInfo addressInfo = new() { buffer = buffer };
            address = device.Api.vkGetBufferDeviceAddress(&addressInfo);
        }

        return Result.Success(
            new VulkanBuffer
            {
                Buffer = buffer,
                Allocation = allocation,
                Description = description,
                Mapped = (byte*)info.pMappedData,
                Address = address,
            }
        );
    }

    private void Free(VulkanBuffer buffer) => vmaDestroyBuffer(_allocator, buffer.Buffer, buffer.Allocation);

    /// <summary>
    /// Creates an acceleration structure of a type over geometries, at the driver's size, with its buffer, its scratch
    /// and its place in the heap.
    /// </summary>
    private Result<GpuAcceleration> CreateAcceleration(
        VkAccelerationStructureTypeKHR type,
        VkAccelerationStructureGeometryKHR[] geometries,
        uint[] counts,
        string name
    )
    {
        if (!device.Features.HasRayQuery)
            return Result.Failure("the GPU traces no rays.");

        VkAccelerationStructureBuildSizesInfoKHR sizes;
        fixed (VkAccelerationStructureGeometryKHR* geometriesPointer = geometries)
        fixed (uint* countsPointer = counts)
        {
            VkAccelerationStructureBuildGeometryInfoKHR buildInfo = new()
            {
                type = type,
                flags = VulkanAcceleration.GetBuildFlags(type),
                mode = VkBuildAccelerationStructureModeKHR.Build,
                geometryCount = (uint)geometries.Length,
                pGeometries = geometriesPointer,
            };
            sizes = new VkAccelerationStructureBuildSizesInfoKHR();
            device.Api.vkGetAccelerationStructureBuildSizesKHR(
                VkAccelerationStructureBuildTypeKHR.Device,
                &buildInfo,
                countsPointer,
                &sizes
            );
        }

        Result<VulkanBuffer> buffer = CreateVulkanBuffer(
            new BufferDescription(name, (long)sizes.accelerationStructureSize, BufferUsages.Acceleration)
        );
        // A block holds many buffers, so the scratch's address takes the driver's alignment for a build's scratch.
        Result<VulkanBuffer> scratch = CreateVulkanBuffer(
            new BufferDescription($"{name} scratch", (long)Math.Max(sizes.buildScratchSize, 256)),
            device.Limits.ScratchAlignment
        );
        if (!buffer.Ok || !scratch.Ok)
        {
            if (buffer.Ok)
                Free(buffer.Value);

            if (scratch.Ok)
                Free(scratch.Value);

            return Result.Failure($"{name} was not made: {buffer.Error}{scratch.Error}");
        }

        return AddAcceleration(type, buffer.Value, scratch.Value, geometries, counts, name);
    }

    /// <summary>
    /// Makes a structure of <paramref name="type"/> over its <paramref name="buffer"/> and puts it in the heap; if that
    /// fails, it frees the buffers.
    /// </summary>
    private Result<GpuAcceleration> AddAcceleration(
        VkAccelerationStructureTypeKHR type,
        VulkanBuffer buffer,
        VulkanBuffer? scratch,
        VkAccelerationStructureGeometryKHR[] geometries,
        uint[] counts,
        string name
    )
    {
        VkAccelerationStructureCreateInfoKHR createInfo = new()
        {
            buffer = buffer.Buffer,
            offset = 0,
            size = (ulong)buffer.Description.Bytes,
            type = type,
        };
        VkAccelerationStructureKHR handle;
        VkResult result = device.Api.vkCreateAccelerationStructureKHR(&createInfo, null, &handle);
        if (result != VkResult.Success)
        {
            Free(buffer);
            if (scratch is not null)
                Free(scratch);

            return Result.Failure($"Vulkan could not make {name}: {result}.");
        }

        VkAccelerationStructureDeviceAddressInfoKHR addressInfo = new() { accelerationStructure = handle };
        VulkanAcceleration acceleration = new()
        {
            Handle = handle,
            Buffer = buffer,
            Scratch = scratch,
            Type = type,
            Name = name,
            Geometries = geometries,
            PrimitiveCounts = counts,
            Address = device.Api.vkGetAccelerationStructureDeviceAddressKHR(&addressInfo),
        };
        if (!Accelerations.TryAdd(acceleration, out uint id))
        {
            Free(acceleration);

            return Result.Failure($"the heap holds its {VulkanHeap.Accelerations} acceleration structures already.");
        }

        // Only a top-level structure is traced through; a bottom-level one is reached by its address.
        if (type == VkAccelerationStructureTypeKHR.TopLevel)
            heap.WriteAcceleration(id, handle);

        Name(VkObjectType.AccelerationStructureKHR, handle.Handle, name);

        return Result.Success(new GpuAcceleration(id, acceleration.Address));
    }

    /// <summary>
    /// Destroys the pipeline, and a bound shader's own layout and its sets' layouts. The heap's layout is not its own.
    /// </summary>
    private void Free(VulkanPipeline pipeline)
    {
        device.Api.vkDestroyPipeline(pipeline.Pipeline);
        if (pipeline.SetLayouts.Length == 0)
            return;

        device.Api.vkDestroyPipelineLayout(pipeline.Layout);
        foreach (VkDescriptorSetLayout layout in pipeline.SetLayouts)
        {
            device.Api.vkDestroyDescriptorSetLayout(layout);
        }
    }

    private void Free(VulkanAcceleration acceleration)
    {
        device.Api.vkDestroyAccelerationStructureKHR(acceleration.Handle, null);
        Free(acceleration.Buffer);
        if (acceleration.Scratch is { } scratch)
            Free(scratch);
    }

    private void Free(VulkanTexture texture)
    {
        foreach (VkImageView view in texture.LevelViews)
        {
            if (view != texture.View)
                device.Api.vkDestroyImageView(view);
        }

        if (texture.View.IsNotNull)
            device.Api.vkDestroyImageView(texture.View);

        if (texture.IsWindow)
            return;

        // A transient texture's memory is its block's, which frees it.
        if (texture.Allocation is null)
            device.Api.vkDestroyImage(texture.Image);
        else
            vmaDestroyImage(_allocator, texture.Image, texture.Allocation);
    }

    private Result<GpuPipeline> AddPipeline(VkPipeline pipeline, VkPipelineBindPoint bindPoint)
    {
        if (Pipelines.TryAdd(new VulkanPipeline { Pipeline = pipeline, BindPoint = bindPoint }, out uint id))
            return Result.Success(new GpuPipeline(id));

        device.Api.vkDestroyPipeline(pipeline);

        return Result.Failure("the heap holds every pipeline it can already.");
    }

    private Result<VulkanTexture> CreateVulkanTexture(in TextureDescription description)
    {
        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VmaAllocationCreateInfo allocationInfo = new() { usage = VMA_MEMORY_USAGE_AUTO };
        VkImage image;
        VmaAllocation_T* allocation;
        VkResult result = vmaCreateImage(_allocator, &createInfo, &allocationInfo, &image, &allocation, null);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not make the texture {description.Name}: {result}.");

        NameAllocation(allocation, description.Name);

        return AddViews(image, allocation, description);
    }

    /// <summary>
    /// Makes the texture of an image and its memory, with its views. A view that fails frees the image.
    /// </summary>
    private Result<VulkanTexture> AddViews(
        VkImage image,
        VmaAllocation_T* allocation,
        in TextureDescription description
    )
    {
        // A texture only copied to and from has no view to make: Vulkan refuses one, and nothing reads it through one.
        bool isViewed =
            (
                description.Usage
                & (
                    TextureUsages.Sampled
                    | TextureUsages.Storage
                    | TextureUsages.ColorTarget
                    | TextureUsages.DepthTarget
                )
            ) != 0;
        VulkanTexture texture = new()
        {
            Image = image,
            Allocation = allocation,
            Description = description,
            LevelViews = new VkImageView[isViewed ? description.Levels : 0],
            Accesses = new GpuAccess[description.Levels],
        };
        if (!isViewed)
            return Result.Success(texture);

        // A view that fails frees the texture with the views made so far; a null one is nothing to Vulkan.
        Result<VkImageView> view = CreateView(image, description, 0, description.Levels);
        if (!view.Ok)
        {
            Free(texture);

            return Result.Failure(view.Error);
        }

        texture.View = view.Value;
        for (int level = 0; level < description.Levels; level++)
        {
            Result<VkImageView> levelView = CreateView(image, description, level, 1);
            if (!levelView.Ok)
            {
                Free(texture);

                return Result.Failure(levelView.Error);
            }

            texture.LevelViews[level] = levelView.Value;
        }

        return Result.Success(texture);
    }

    /// <summary>
    /// Creates a view of <paramref name="levels"/> levels from <paramref name="firstLevel"/>: the whole texture for
    /// sampling, or one level for writing and drawing into.
    /// </summary>
    private Result<VkImageView> CreateView(VkImage image, in TextureDescription description, int firstLevel, int levels)
    {
        VkImageViewCreateInfo createInfo = new()
        {
            image = image,
            viewType = description.Kind.ToViewType(),
            format = description.Format.ToVulkan(),
            components = VkComponentMapping.Identity,
            subresourceRange = new VkImageSubresourceRange(
                description.Format.ToAspect(),
                (uint)firstLevel,
                (uint)levels,
                0,
                1
            ),
        };
        VkResult result = device.Api.vkCreateImageView(&createInfo, out VkImageView view);

        return result == VkResult.Success
            ? Result.Success(view)
            : Result.Failure($"Vulkan could not view the texture {description.Name}: {result}.");
    }

    private Result<VkShaderModule> CreateModule(ReadOnlyMemory<byte> spirv)
    {
        if (spirv.Length == 0 || spirv.Length % 4 != 0)
            return Result.Failure($"{spirv.Length} bytes are not SPIR-V.");

        fixed (byte* code = spirv.Span)
        {
            VkShaderModuleCreateInfo createInfo = new() { codeSize = (nuint)spirv.Length, pCode = (uint*)code };
            VkResult result = device.Api.vkCreateShaderModule(&createInfo, out VkShaderModule module);

            return result == VkResult.Success
                ? Result.Success(module)
                : Result.Failure($"Vulkan refused the shader's SPIR-V: {result}.");
        }
    }

    /// <summary>
    /// Names an allocation by its resource, so the allocator's statistics tell what holds the memory.
    /// </summary>
    private void NameAllocation(VmaAllocation_T* allocation, string name)
    {
        fixed (byte* pointer = Encoding.UTF8.GetBytes(name + "\0"))
        {
            vmaSetAllocationName(_allocator, allocation, pointer);
        }
    }

    /// <summary>
    /// Gives the object the name that a GPU debugger shows, when the debug extension is there and the name is not
    /// empty.
    /// </summary>
    private void Name(VkObjectType type, ulong handle, string name)
    {
        if (!device.HasDebugUtils || name.Length == 0)
            return;

        VkResult result = device.InstanceApi.vkSetDebugUtilsObjectNameEXT(device.Device, type, handle, name);
        if (result != VkResult.Success)
            Log.Verbose($"{name} could not be named for the debugger: {result}.");
    }
}
