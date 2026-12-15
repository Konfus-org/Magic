using Magic.Graphics.Graph;

namespace Magic.Graphics.Api;

/// <summary>
/// A frame's commands as a value: passes in the order they run, each with what it uses, in batches.
/// </summary>
/// <remarks>
/// Gems record it into <see cref="RenderGraph"/> and Core hands it to <see cref="IGraphicsApi.Present"/>. Only the GPU
/// provider turns it into API calls. It holds until the graph records the next frame, so read it in
/// <see cref="IGraphicsApi.Present"/> and keep nothing of it.
/// </remarks>
/// <param name="Passes">The passes, batch by batch.</param>
/// <param name="BatchStarts">
/// The index of the first pass of each batch, in order. The passes of a batch do not depend on each other, so the GPU
/// provider puts in the barriers of a whole batch as one, before its first pass.
/// </param>
public readonly record struct GpuCommands(ReadOnlyMemory<GpuPass> Passes, ReadOnlyMemory<int> BatchStarts)
{
    /// <summary>
    /// The passes of batch <paramref name="batch"/>.
    /// </summary>
    public ReadOnlySpan<GpuPass> GetBatch(int batch)
    {
        ReadOnlySpan<int> starts = BatchStarts.Span;
        int start = starts[batch];
        int end = batch + 1 < starts.Length ? starts[batch + 1] : Passes.Length;

        return Passes.Span[start..end];
    }
}
