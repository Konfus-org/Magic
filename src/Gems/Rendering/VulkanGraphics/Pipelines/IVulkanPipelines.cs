using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.VulkanGraphics.Pipelines;

// Builds the pipelines that VulkanShaders asks for on the GPU.
internal interface IVulkanPipelines
{
    // How many pipelines it holds.
    int Count { get; }

    // Builds the pipeline of the compute entry compute, named name for the
    // debugger.
    Result<VulkanPipeline> Create(CompiledShader compute, string name);

    // Builds the pipeline that draws with shaders into targets of colorFormats
    // and depthFormat. Any thread.
    // colorFormats is in the order of the targets, and is empty for a depth-only draw. depthFormat is
    // GpuFormat.Unknown for no depth target.
    Result<VulkanPipeline> Create(
        CompiledShader vertex,
        CompiledShader pixel,
        in DrawShaders shaders,
        ReadOnlySpan<GpuFormat> colorFormats,
        GpuFormat depthFormat
    );
}
