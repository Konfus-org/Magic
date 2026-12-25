using System.Drawing;
using Magic.Graphics.Api;

namespace Magic.Graphics.Graph;

/// <summary>
/// A draw pass that <see cref="RenderGraph.Draw"/> begins: declare what it reads, then end it with what it draws.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barriers from these declarations. The graph declares the targets, the index buffer of
/// an indexed draw, and the arguments and counts of an indirect draw itself.
/// </remarks>
public readonly ref struct DrawPass
{
    // The bytes of the arguments of one draw, and of one indexed draw.
    private const uint DrawArgumentsBytes = 16;
    private const uint IndexedDrawArgumentsBytes = 20;

    private readonly RenderGraph _graph;

    internal DrawPass(RenderGraph graph) => _graph = graph;

    public DrawPass Reads(params ReadOnlySpan<Resource> resources) => Use(resources, GpuAccess.ShaderRead);

    /// <summary>
    /// Declares the buffers and storage images that the pass's shaders write, besides its targets, such as a list
    /// that a pixel shader appends to.
    /// </summary>
    public DrawPass Writes(params ReadOnlySpan<Resource> resources) => Use(resources, GpuAccess.ShaderWrite);

    /// <summary>
    /// Declares that the pass reads <paramref name="image"/>, from <see cref="RenderGraph.Read"/>.
    /// </summary>
    /// <remarks>
    /// None declares nothing.
    /// </remarks>
    public DrawPass Reads(in ImageRef image)
    {
        _graph.Use(image, isWrite: false);

        return this;
    }

    /// <summary>
    /// Draws each of <paramref name="draws"/> in order with 32-bit indices from <paramref name="indices"/>, each
    /// clipped to its scissor with its constants pushed.
    /// </summary>
    public void DrawIndexed(GpuBuffer indices, scoped ReadOnlySpan<IndexedDraw> draws)
    {
        _graph.Use(indices, GpuAccess.Index);
        _graph.Record(new GpuCommand { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        foreach (IndexedDraw draw in draws)
        {
            if (!SetScissor(draw.Scissor))
                continue;

            _graph.Record(new GpuCommand { Kind = GpuCommandKind.PushConstants, Constants = draw.Constants });
            _graph.Record(
                new GpuCommand
                {
                    Kind = GpuCommandKind.DrawIndexed,
                    X = draw.IndexCount,
                    Z = draw.FirstIndex,
                }
            );
        }

        _graph.Record(null, endPass: true);
    }

    /// <summary>
    /// Draws three vertices with no buffers, clipped to <paramref name="scissor"/>, with the pass's constants: the
    /// triangle of <see cref="DrawShaders.CreateFullscreen"/>.
    /// </summary>
    /// <remarks>
    /// A scissor with no pixels draws nothing, and the pass still loads its targets.
    /// </remarks>
    public void DrawTriangle(Rectangle scissor)
    {
        if (SetScissor(scissor))
            _graph.Record(new GpuCommand { Kind = GpuCommandKind.Draw, X = 3 });

        _graph.Record(null, endPass: true);
    }

    /// <summary>
    /// Draws each range of <paramref name="ranges"/> as many times as the unsigned count at its count offset in
    /// <paramref name="count"/>, up to its most draws.
    /// </summary>
    /// <remarks>
    /// The arguments of a range start at its arguments offset in <paramref name="arguments"/>, 16 bytes apart. Each is
    /// four unsigned integers: vertices, instances, first vertex, first instance.
    /// </remarks>
    public void DrawIndirectCount(GpuBuffer arguments, GpuBuffer count, scoped ReadOnlySpan<IndirectRange> ranges)
    {
        UseIndirect(arguments, count);
        foreach (IndirectRange range in ranges)
        {
            _graph.Record(
                new GpuCommand
                {
                    Kind = GpuCommandKind.DrawIndirectCount,
                    Id = arguments.Id,
                    Offset = range.ArgumentsOffset,
                    Id2 = count.Id,
                    Offset2 = range.CountOffset,
                    X = range.MaxDraws,
                    Y = DrawArgumentsBytes,
                }
            );
        }

        _graph.Record(null, endPass: true);
    }

    /// <summary>
    /// Draws each range of <paramref name="ranges"/> with 32-bit indices from <paramref name="indices"/>, as many times
    /// as the unsigned count at its count offset in <paramref name="count"/>, up to its most draws.
    /// </summary>
    /// <remarks>
    /// The arguments of a range start at its arguments offset in <paramref name="arguments"/>, 20 bytes apart. Each is
    /// five 32-bit integers: indices, instances, first index, vertex offset (signed), first instance.
    /// </remarks>
    public void DrawIndexedIndirectCount(
        GpuBuffer indices,
        GpuBuffer arguments,
        GpuBuffer count,
        scoped ReadOnlySpan<IndirectRange> ranges
    )
    {
        _graph.Use(indices, GpuAccess.Index);
        UseIndirect(arguments, count);
        _graph.Record(new GpuCommand { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        foreach (IndirectRange range in ranges)
        {
            _graph.Record(
                new GpuCommand
                {
                    Kind = GpuCommandKind.DrawIndexedIndirectCount,
                    Id = arguments.Id,
                    Offset = range.ArgumentsOffset,
                    Id2 = count.Id,
                    Offset2 = range.CountOffset,
                    X = range.MaxDraws,
                    Y = IndexedDrawArgumentsBytes,
                }
            );
        }

        _graph.Record(null, endPass: true);
    }

    // Clips the draws after it to scissor. False for a scissor with no pixels: its draw is left
    // out, as a negative size would wrap round to a huge one.
    private bool SetScissor(Rectangle scissor)
    {
        if (scissor.Width <= 0 || scissor.Height <= 0)
            return false;

        _graph.Record(
            new GpuCommand
            {
                Kind = GpuCommandKind.SetScissor,
                X = (uint)scissor.X,
                Y = (uint)scissor.Y,
                Z = (uint)scissor.Width,
                W = (uint)scissor.Height,
            }
        );

        return true;
    }

    private void UseIndirect(GpuBuffer arguments, GpuBuffer count)
    {
        _graph.Use(arguments, GpuAccess.Indirect);
        _graph.Use(count, GpuAccess.Indirect);
    }

    private DrawPass Use(scoped ReadOnlySpan<Resource> resources, GpuAccess access)
    {
        _graph.Use(resources, access);

        return this;
    }
}
