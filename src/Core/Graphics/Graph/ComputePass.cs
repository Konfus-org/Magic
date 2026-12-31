using Magic.Graphics.Api;
using Magic.Graphics.Shaders;

namespace Magic.Graphics.Graph;

/// <summary>
/// A compute pass that <see cref="RenderGraph.Compute(string, in ShaderEntry, in GpuConstants, RenderStage)"/> begins:
/// declare what it reads and writes, then end it with a dispatch.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barriers from these declarations. It ignores an access of <c>None</c>. An indirect
/// dispatch declares its arguments itself.
/// </remarks>
public readonly ref struct ComputePass
{
    private readonly RenderGraph _graph;

    internal ComputePass(RenderGraph graph) => _graph = graph;

    public ComputePass Reads(params ReadOnlySpan<Resource> resources) => Use(resources, GpuAccess.ShaderRead);

    public ComputePass Reads(GpuTexture texture, int level)
    {
        _graph.Use(texture, GpuAccess.ShaderRead, level);

        return this;
    }

    /// <summary>
    /// Declares that the pass reads <paramref name="image"/>, from <see cref="RenderGraph.Read"/>.
    /// </summary>
    /// <remarks>
    /// None declares nothing.
    /// </remarks>
    public ComputePass Reads(in ImageRef image)
    {
        _graph.Use(image, isWrite: false);

        return this;
    }

    public ComputePass Writes(params ReadOnlySpan<Resource> resources) => Use(resources, GpuAccess.ShaderWrite);

    /// <summary>
    /// Declares that the pass writes <paramref name="image"/>, from <see cref="RenderGraph.Write"/>.
    /// </summary>
    /// <remarks>
    /// None declares nothing.
    /// </remarks>
    public ComputePass Writes(in ImageRef image)
    {
        _graph.Use(image, isWrite: true);

        return this;
    }

    public ComputePass Writes(GpuTexture texture, int level)
    {
        _graph.Use(texture, GpuAccess.ShaderWrite, level);

        return this;
    }

    public void Dispatch(uint groupsX, uint groupsY = 1, uint groupsZ = 1)
    {
        _graph.Add(
            new GpuCommand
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
            new GpuCommand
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
    /// Dispatches three unsigned group counts read from <paramref name="arguments"/> at <paramref name="offset"/>, and
    /// declares <paramref name="arguments"/> as an indirect read.
    /// </summary>
    public void DispatchIndirect(GpuBuffer arguments, ulong offset)
    {
        _graph.Use(arguments, GpuAccess.Indirect);
        _graph.Add(
            new GpuCommand
            {
                Kind = GpuCommandKind.DispatchIndirect,
                Id = arguments.Id,
                Offset = offset,
            }
        );
        _graph.EndPass();
    }

    private ComputePass Use(scoped ReadOnlySpan<Resource> resources, GpuAccess access)
    {
        _graph.Use(resources, access);

        return this;
    }
}
