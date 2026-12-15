using System.Drawing;
using Magic.Graphics.Api;

namespace Magic.Graphics.Graph;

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
