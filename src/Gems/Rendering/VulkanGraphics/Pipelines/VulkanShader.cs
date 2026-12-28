using Magic.Graphics.Api;
using Magic.Graphics.Shaders;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// A shader as the provider holds it: where its build is, and for a compute shader, its pipeline and group size.
/// </summary>
internal sealed class VulkanShader
{
    /// <summary>
    /// Where the compile is, and for a compute shader, the build of its pipeline.
    /// </summary>
    public GpuState State { get; set; }

    /// <summary>
    /// The vertex shaders whose draw pipelines with this pixel shader did not build, until one of the two compiles
    /// again.
    /// </summary>
    /// <remarks>
    /// Kept here and not with the pipelines, as a gem asks for no pipeline of a failed shader, so its pipeline goes.
    /// </remarks>
    public HashSet<ShaderEntry> FailedVertices { get; } = [];

    /// <summary>
    /// Whether the passes can use what compiled last.
    /// </summary>
    public bool IsUsable => State.IsUsable && FailedVertices.Count == 0;

    /// <summary>
    /// A vertex or pixel shader's compiled code, which draw pipelines are built from.
    /// </summary>
    public CompiledShader? Compiled { get; set; }

    public VulkanPipeline? Pipeline { get; set; }

    /// <summary>
    /// How many draw pipelines of this pixel shader a worker builds that have none before them to draw with.
    /// </summary>
    public int BuildingPipelineCount { get; set; }

    /// <summary>
    /// How many draw pipelines of this pixel shader draw with the code before the last compile, until each is built
    /// again.
    /// </summary>
    public int RebuildingPipelineCount { get; set; }

    public (uint X, uint Y, uint Z) GroupSize { get; set; }

    /// <summary>
    /// Counts the compiles that started after the first, as a file of the shader changed: only the newest one lands.
    /// </summary>
    public int CompileCount { get; set; }
}
