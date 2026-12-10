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
/// One range of indirect draws of <see cref="DrawPass.DrawIndirectCount"/> or
/// <see cref="DrawPass.DrawIndexedIndirectCount"/>: the byte offset of its arguments, the byte offset of its count, and
/// its most draws.
/// </summary>
public readonly record struct IndirectRange(ulong ArgumentsOffset, ulong CountOffset, uint MaxDraws);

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

    public DrawPass Reads(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.ShaderRead);

    /// <summary>
    /// Declares the buffers and storage images that the pass's shaders write, besides its targets, such as a list
    /// that a pixel shader appends to.
    /// </summary>
    public DrawPass Writes(params ReadOnlySpan<GpuResource> resources) => Use(resources, GpuAccess.ShaderWrite);

    /// <summary>
    /// Declares that the pass reads <paramref name="image"/>, from <see cref="RenderGraph.Read"/>. None declares
    /// nothing.
    /// </summary>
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
            _graph.Add(
                new()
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

        _graph.EndPass();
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
        _graph.Add(new() { Kind = GpuCommandKind.BindIndexBuffer, Id = indices.Id });
        foreach (IndirectRange range in ranges)
        {
            _graph.Add(
                new()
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

        _graph.EndPass();
    }

    private void UseIndirect(GpuBuffer arguments, GpuBuffer count)
    {
        _graph.Use(arguments, GpuAccess.Indirect);
        _graph.Use(count, GpuAccess.Indirect);
    }

    private DrawPass Use(scoped ReadOnlySpan<GpuResource> resources, GpuAccess access)
    {
        _graph.Use(resources, access);

        return this;
    }
}
