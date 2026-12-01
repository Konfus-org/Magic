using System.Drawing;

namespace Magic.Graphics;

/// <summary>
/// One indexed draw of a <see cref="DrawPass"/>: <see cref="IndexCount"/> indices from <see cref="FirstIndex"/>,
/// clipped to <see cref="Scissor"/>, with <see cref="Constants"/> pushed over the pass's.
/// </summary>
public readonly record struct IndexedDraw
{
    public required Rectangle Scissor { get; init; }

    public required GpuConstants Constants { get; init; }

    public required uint IndexCount { get; init; }

    public uint FirstIndex { get; init; }
}

/// <summary>
/// One range of indirect draws of <see cref="DrawPass.DrawIndexedIndirectCount(GpuBuffer, GpuBuffer, GpuBuffer,
/// ReadOnlySpan{IndirectRange}, uint)"/>: where its arguments and its count are, its most draws, and the constants
/// pushed before it when <see cref="PushesConstants"/> is true.
/// </summary>
public readonly record struct IndirectRange(ulong ArgumentsOffset, ulong CountOffset, uint MaxDraws)
{
    public GpuConstants Constants { get; init; }

    public bool PushesConstants { get; init; }
}

/// <summary>
/// A draw pass that <see cref="RenderGraph.Draw"/> begins: declare what it reads, then end it with what it draws.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barriers from these declarations. The graph declares the targets, the index buffer of
/// an indexed draw, and the arguments and counts of an indirect draw itself.
/// </remarks>
public readonly ref struct DrawPass
{
    private readonly RenderGraph _graph;

    internal DrawPass(RenderGraph graph) => _graph = graph;

    public DrawPass Reads(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.ShaderRead);

    /// <summary>
    /// Draws each of <paramref name="draws"/> in order with 32-bit indices from <paramref name="indices"/>, each
    /// clipped to its scissor with its constants pushed.
    /// </summary>
    public void DrawIndexed(GpuBuffer indices, scoped ReadOnlySpan<IndexedDraw> draws)
    {
        _graph.Use(indices, GpuAccess.Index);
        _graph.Add(new() { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        foreach (IndexedDraw draw in draws)
        {
            // A draw with no pixels to draw into is left out, as a negative size would wrap round to a huge one.
            if (draw.Scissor.Width <= 0 || draw.Scissor.Height <= 0)
                continue;

            _graph.Add(
                new()
                {
                    Kind = GpuCommandKind.SetScissor,
                    X = (uint)draw.Scissor.X,
                    Y = (uint)draw.Scissor.Y,
                    Z = (uint)draw.Scissor.Width,
                    W = (uint)draw.Scissor.Height,
                }
            );
            _graph.PushConstants(draw.Constants);
            _graph.Add(
                new()
                {
                    Kind = GpuCommandKind.DrawIndexed,
                    X = draw.IndexCount,
                    Z = draw.FirstIndex,
                }
            );
        }

        _graph.EndPass();
    }

    /// <summary>
    /// Declares that the pass reads <paramref name="resources"/> as the arguments or counts of an indirect command.
    /// </summary>
    /// <remarks>
    /// The indirect draws declare their own arguments and counts, so this is only needed for another indirect read.
    /// </remarks>
    public DrawPass Indirect(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.Indirect);

    /// <summary>
    /// Draws as many times as the unsigned count at <paramref name="countOffset"/> in <paramref name="count"/>, up to
    /// <paramref name="maxDraws"/>.
    /// </summary>
    /// <remarks>
    /// The arguments start at <paramref name="argumentsOffset"/> in <paramref name="arguments"/>,
    /// <paramref name="stride"/> bytes apart. Each is four unsigned integers: vertices, instances, first vertex, first
    /// instance.
    /// </remarks>
    public void DrawIndirectCount(
        GpuBuffer arguments,
        ulong argumentsOffset,
        GpuBuffer count,
        ulong countOffset,
        uint maxDraws,
        uint stride = 16
    )
    {
        UseIndirect(arguments, count);
        _graph.Add(
            new()
            {
                Kind = GpuCommandKind.DrawIndirectCount,
                Id = arguments.Id,
                Offset = argumentsOffset,
                Id2 = count.Id,
                Offset2 = countOffset,
                X = maxDraws,
                Y = stride,
            }
        );
        _graph.EndPass();
    }

    /// <summary>
    /// <see cref="DrawIndirectCount(GpuBuffer, ulong, GpuBuffer, ulong, uint, uint)"/> for several ranges of arguments
    /// in one pass, each with its own count. Each range is its arguments' offset, its count's offset and its most draws.
    /// </summary>
    public void DrawIndirectCount(
        GpuBuffer arguments,
        GpuBuffer count,
        scoped ReadOnlySpan<IndirectRange> ranges,
        uint stride = 16
    )
    {
        UseIndirect(arguments, count);
        foreach (IndirectRange range in ranges)
        {
            if (range.PushesConstants)
                _graph.PushConstants(range.Constants);

            _graph.Add(
                new()
                {
                    Kind = GpuCommandKind.DrawIndirectCount,
                    Id = arguments.Id,
                    Offset = range.ArgumentsOffset,
                    Id2 = count.Id,
                    Offset2 = range.CountOffset,
                    X = range.MaxDraws,
                    Y = stride,
                }
            );
        }

        _graph.EndPass();
    }

    /// <summary>
    /// Draws with 32-bit indices from <paramref name="indices"/> as many times as the unsigned count at
    /// <paramref name="countOffset"/> in <paramref name="count"/>, up to <paramref name="maxDraws"/>.
    /// </summary>
    /// <remarks>
    /// The arguments start at <paramref name="argumentsOffset"/> in <paramref name="arguments"/>,
    /// <paramref name="stride"/> bytes apart. Each is five 32-bit integers: indices, instances, first index, vertex
    /// offset (signed), first instance. Declare the arguments and the count with <see cref="Indirect"/>.
    /// </remarks>
    public void DrawIndexedIndirectCount(
        GpuBuffer indices,
        GpuBuffer arguments,
        ulong argumentsOffset,
        GpuBuffer count,
        ulong countOffset,
        uint maxDraws,
        uint stride = 20
    )
    {
        _graph.Use(indices, GpuAccess.Index);
        UseIndirect(arguments, count);
        _graph.Add(new() { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        AddIndexedIndirectCount(arguments, argumentsOffset, count, countOffset, maxDraws, stride);
        _graph.EndPass();
    }

    /// <summary>
    /// <see cref="DrawIndexedIndirectCount(GpuBuffer, GpuBuffer, ulong, GpuBuffer, ulong, uint, uint)"/> for several
    /// ranges of arguments in one pass, each with its own count, and the same index buffer. Each range is its arguments' offset, its count's offset and its most draws.
    /// </summary>
    public void DrawIndexedIndirectCount(
        GpuBuffer indices,
        GpuBuffer arguments,
        GpuBuffer count,
        scoped ReadOnlySpan<IndirectRange> ranges,
        uint stride = 20
    )
    {
        _graph.Use(indices, GpuAccess.Index);
        UseIndirect(arguments, count);
        _graph.Add(new() { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        foreach (IndirectRange range in ranges)
        {
            if (range.PushesConstants)
                _graph.PushConstants(range.Constants);

            AddIndexedIndirectCount(arguments, range.ArgumentsOffset, count, range.CountOffset, range.MaxDraws, stride);
        }

        _graph.EndPass();
    }

    /// <summary>
    /// Declares the arguments and the count of an indirect draw as indirect reads.
    /// </summary>
    private void UseIndirect(GpuBuffer arguments, GpuBuffer count)
    {
        _graph.Use(arguments, GpuAccess.Indirect);
        _graph.Use(count, GpuAccess.Indirect);
    }

    private void AddIndexedIndirectCount(
        GpuBuffer arguments,
        ulong argumentsOffset,
        GpuBuffer count,
        ulong countOffset,
        uint maxDraws,
        uint stride
    ) =>
        _graph.Add(
            new()
            {
                Kind = GpuCommandKind.DrawIndexedIndirectCount,
                Id = arguments.Id,
                Offset = argumentsOffset,
                Id2 = count.Id,
                Offset2 = countOffset,
                X = maxDraws,
                Y = stride,
            }
        );

    private DrawPass Use(scoped ReadOnlySpan<GpuResource> resources, GpuAccess access)
    {
        _graph.Use(resources, access);

        return this;
    }
}
