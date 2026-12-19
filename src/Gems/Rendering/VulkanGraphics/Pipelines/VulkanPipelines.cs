using System.Diagnostics;
using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Heap;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// Builds, holds and frees the pipelines.
/// </summary>
/// <remarks>
/// A draw pipeline builds on a worker, so the set of held pipelines is under a lock.
///
/// Each pipeline has the heap's one layout. A graphics pipeline takes no vertex layout, because the vertex entry
/// reads the vertices from the heap. Viewport and scissor are commands. The pipelines build with no pipeline cache of
/// Magic's: the driver keeps its own on the disk, and a cache of Magic's held all that it ever built in memory.
/// </remarks>
internal sealed unsafe class VulkanPipelines(VulkanDevice device, VulkanHeap heap, Meter meter)
{
    private readonly Histogram<double> _buildDuration = meter.CreateHistogram<double>(
        "magic.gems.vulkan_graphics.pipeline.load.duration",
        "s",
        "One pipeline's build, tagged with its kind: compute or graphics."
    );

    private readonly HashSet<VulkanPipeline> _held = [];

    /// <summary>
    /// How many pipelines it holds.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_held)
            {
                return _held.Count;
            }
        }
    }

    /// <summary>
    /// Builds the pipeline of the compute entry <paramref name="compute"/>, named <paramref name="name"/> for the
    /// debugger.
    /// </summary>
    public Result<VulkanPipeline> Create(CompiledShader compute, string name)
    {
        Result<VkShaderModule> module = CreateModule(compute.Spirv);
        if (!module.Ok)
            return Result.Failure(module.Error);

        using NativeStrings entry = new([compute.EntryPoint]);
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
        VkResult result = device.Api.vkCreateComputePipelines(VkPipelineCache.Null, 1, &createInfo, &pipeline);
        RecordBuild(buildStart, "compute");
        device.Api.vkDestroyShaderModule(module.Value);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not build the compute pipeline {name}: {result}.");

        device.NameObject(VkObjectType.Pipeline, pipeline.Handle, name);

        return Result.Success(Add(pipeline, VkPipelineBindPoint.Compute));
    }

    /// <summary>
    /// Builds the pipeline that draws with <paramref name="shaders"/> into targets of <paramref name="colorFormats"/>
    /// and <paramref name="depthFormat"/>.
    /// </summary>
    /// <param name="vertex">The compiled vertex entry of <paramref name="shaders"/>.</param>
    /// <param name="pixel">The compiled pixel entry of <paramref name="shaders"/>.</param>
    /// <param name="shaders">How the pipeline tests depth, blends, culls and clamps depth, and its name.</param>
    /// <param name="colorFormats">The colour targets it draws into, in order; none for a depth-only draw.</param>
    /// <param name="depthFormat">The depth target it draws into; <see cref="GpuFormat.Unknown"/> for none.</param>
    public Result<VulkanPipeline> Create(
        CompiledShader vertex,
        CompiledShader pixel,
        in DrawShaders shaders,
        ReadOnlySpan<GpuFormat> colorFormats,
        GpuFormat depthFormat
    )
    {
        Result<VkShaderModule> vertexModule = CreateModule(vertex.Spirv);
        if (!vertexModule.Ok)
            return Result.Failure(vertexModule.Error);

        Result<VkShaderModule> pixelModule = CreateModule(pixel.Spirv);
        if (!pixelModule.Ok)
        {
            device.Api.vkDestroyShaderModule(vertexModule.Value);

            return Result.Failure(pixelModule.Error);
        }

        using NativeStrings entries = new([vertex.EntryPoint, pixel.EntryPoint]);
        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo
        {
            stage = VkShaderStageFlags.Vertex,
            module = vertexModule.Value,
            pName = entries.Pointers[0],
        };
        stages[1] = new VkPipelineShaderStageCreateInfo
        {
            stage = VkShaderStageFlags.Fragment,
            module = pixelModule.Value,
            pName = entries.Pointers[1],
        };

        int colorCount = colorFormats.Length;
        VkFormat* vulkanFormats = stackalloc VkFormat[Math.Max(1, colorCount)];
        VkPipelineColorBlendAttachmentState* blends =
            stackalloc VkPipelineColorBlendAttachmentState[Math.Max(1, colorCount)];
        for (int i = 0; i < colorCount; i++)
        {
            vulkanFormats[i] = colorFormats[i].ToVulkan();
            blends[i] = shaders.Blend.ToBlendState();
        }

        VkPipelineRenderingCreateInfo rendering = new()
        {
            colorAttachmentCount = (uint)colorCount,
            pColorAttachmentFormats = vulkanFormats,
            depthAttachmentFormat = depthFormat.ToVulkan(),
        };
        VkPipelineVertexInputStateCreateInfo vertexInput = new();
        VkPipelineInputAssemblyStateCreateInfo assembly = new(VkPrimitiveTopology.TriangleList, false);
        VkPipelineViewportStateCreateInfo viewport = new(1, 1);
        VkPipelineRasterizationStateCreateInfo rasterization = new(
            shaders.Cull.ToVulkan(),
            VkPolygonMode.Fill,
            VkFrontFace.Clockwise
        )
        {
            depthClampEnable = shaders.DepthClamp,
        };
        VkPipelineMultisampleStateCreateInfo multisample = new(VkSampleCountFlags.Count1);
        // Depth is reversed, so nearer is greater.
        VkPipelineDepthStencilStateCreateInfo depth = new(
            shaders.Depth != DepthMode.None,
            shaders.Depth is DepthMode.TestAndWrite or DepthMode.Always,
            shaders.Depth == DepthMode.Always ? VkCompareOp.Always : VkCompareOp.GreaterOrEqual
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
        VkResult result = device.Api.vkCreateGraphicsPipelines(VkPipelineCache.Null, 1, &createInfo, &pipeline);
        RecordBuild(buildStart, "graphics");
        device.Api.vkDestroyShaderModule(vertexModule.Value);
        device.Api.vkDestroyShaderModule(pixelModule.Value);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not build the graphics pipeline {shaders.Pixel.Name}: {result}.");

        device.NameObject(VkObjectType.Pipeline, pipeline.Handle, shaders.Pixel.Name);

        return Result.Success(Add(pipeline, VkPipelineBindPoint.Graphics));
    }

    /// <summary>
    /// Takes a pipeline out, to free after the frames in flight are done with it.
    /// </summary>
    public void Remove(VulkanPipeline pipeline)
    {
        lock (_held)
        {
            _held.Remove(pipeline);
        }
    }

    /// <summary>
    /// Frees a removed pipeline that no frame uses.
    /// </summary>
    public void Free(VulkanPipeline pipeline) => device.Api.vkDestroyPipeline(pipeline.Pipeline);

    /// <summary>
    /// Frees each pipeline that is still held. Call it only when the GPU is idle.
    /// </summary>
    public void FreeAll()
    {
        foreach (VulkanPipeline pipeline in _held)
        {
            device.Api.vkDestroyPipeline(pipeline.Pipeline);
        }
    }

    private VulkanPipeline Add(VkPipeline pipeline, VkPipelineBindPoint bindPoint)
    {
        VulkanPipeline made = new() { Pipeline = pipeline, BindPoint = bindPoint };
        lock (_held)
        {
            _held.Add(made);
        }

        return made;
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
    /// Records a pipeline's build of <paramref name="kind"/>, which started at <paramref name="startTimestamp"/>.
    /// </summary>
    private void RecordBuild(long startTimestamp, string kind) =>
        _buildDuration.Record(
            Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds,
            new KeyValuePair<string, object?>(Metrics.PhaseTag, kind)
        );
}
