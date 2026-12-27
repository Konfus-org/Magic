using Magic.Graphics.Api;
using Magic.Graphics.Shaders;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// A shader as the provider holds it: where its build is, and for a compute shader, its pipeline and group size.
/// </summary>
internal sealed class VulkanShader
{
    public GpuState State { get; set; }

    /// <summary>
    /// A vertex or pixel shader's compiled code, which draw pipelines are built from.
    /// </summary>
    public CompiledShader? Compiled { get; set; }

    public VulkanPipeline? Pipeline { get; set; }

    /// <summary>
    /// How many draw pipelines of this pixel shader a worker builds.
    /// </summary>
    public int BuildingPipelineCount { get; set; }

    public (uint X, uint Y, uint Z) GroupSize { get; set; }

    /// <summary>
    /// Counts the compiles that started after the first, as a file of the shader changed: only the newest one lands.
    /// </summary>
    public int CompileCount { get; set; }
}
