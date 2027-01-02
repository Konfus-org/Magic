using Magic.Graphics.Api;
using Magic.Graphics.Shaders;

namespace Magic.VulkanGraphics.Pipelines;

// A shader as the graphics API holds it: where its build is, and for a compute shader, its pipeline and group size.
internal sealed class VulkanShader
{
    // Where the compile is, and for a compute shader, the build of its pipeline.
    public GpuState State { get; set; }

    // The vertex shaders whose draw pipelines with this pixel shader did not build, until one of the two compiles
    // again.
    // Kept here and not with the pipelines, as a gem asks for no pipeline of a failed shader, so its pipeline goes.
    public HashSet<ShaderEntry> FailedVertices { get; } = [];

    // Whether the passes can use what compiled last.
    public bool IsUsable => State.IsUsable && FailedVertices.Count == 0;

    // A vertex or pixel shader's compiled code, which draw pipelines are built from.
    public CompiledShader? Compiled { get; set; }

    public VulkanPipeline? Pipeline { get; set; }

    // How many draw pipelines of this pixel shader a worker builds that have none before them to draw with.
    public int BuildingPipelineCount { get; set; }

    // How many draw pipelines of this pixel shader draw with the code before the last compile, until each is built
    // again.
    public int RebuildingPipelineCount { get; set; }

    public (uint X, uint Y, uint Z) GroupSize { get; set; }

    // Counts the compiles that started after the first, as a file of the shader changed: only the newest one lands.
    public int CompileCount { get; set; }
}
