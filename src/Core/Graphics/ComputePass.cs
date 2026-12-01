namespace Magic.Graphics;

/// <summary>
/// A compute pass that <see cref="RenderGraph.Compute(string, in ShaderEntry, in GpuConstants, RenderStage)"/> or
/// <see cref="RenderGraph.Compute(string, in BoundShader, RenderStage)"/> begins: declare what it reads and writes,
/// then end it with a dispatch.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barriers from these declarations. It ignores an access of <c>None</c>. An indirect
/// dispatch declares its arguments itself.
/// </remarks>
public readonly ref struct ComputePass
{
    private readonly RenderGraph _graph;

    internal ComputePass(RenderGraph graph) => _graph = graph;

    public ComputePass Reads(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.ShaderRead);

    public ComputePass Reads(GpuTexture texture, int level)
    {
        _graph.Use(texture, GpuAccess.ShaderRead, level);

        return this;
    }

    public ComputePass Writes(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.ShaderWrite);

    public ComputePass Writes(GpuTexture texture, int level)
    {
        _graph.Use(texture, GpuAccess.ShaderWrite, level);

        return this;
    }

    public void Dispatch(uint groupsX, uint groupsY = 1, uint groupsZ = 1)
    {
        _graph.Add(
            new()
            {
                Kind = GpuCommandKind.Dispatch,
                X = groupsX,
                Y = groupsY,
                Z = groupsZ,
            }
        );
        _graph.EndPass();
    }

    /// <summary>
    /// Dispatches one thread per pixel over <paramref name="width"/> by <paramref name="height"/> in each of
    /// <paramref name="depth"/> slices, in enough groups of the pass's shader to cover them.
    /// </summary>
    public void DispatchOver(int width, int height, int depth = 1)
    {
        _graph.Add(
            new()
            {
                Kind = GpuCommandKind.DispatchThreads,
                X = (uint)width,
                Y = (uint)height,
                Z = (uint)depth,
            }
        );
        _graph.EndPass();
    }

    /// <summary>
    /// Declares that the pass reads <paramref name="resources"/> as the arguments of an indirect command.
    /// </summary>
    /// <remarks>
    /// <see cref="DispatchIndirect"/> declares its own arguments, so this is only needed for another indirect read.
    /// </remarks>
    public ComputePass Indirect(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.Indirect);

    /// <summary>
    /// Dispatches three unsigned group counts read from <paramref name="arguments"/> at <paramref name="offset"/>, and
    /// declares <paramref name="arguments"/> as an indirect read.
    /// </summary>
    public void DispatchIndirect(GpuBuffer arguments, ulong offset)
    {
        _graph.Use(arguments, GpuAccess.Indirect);
        _graph.Add(
            new()
            {
                Kind = GpuCommandKind.DispatchIndirect,
                Id = arguments.Id,
                Offset = offset,
            }
        );
        _graph.EndPass();
    }

    private ComputePass Use(scoped ReadOnlySpan<GpuResource> resources, GpuAccess access)
    {
        _graph.Use(resources, access);

        return this;
    }
}
