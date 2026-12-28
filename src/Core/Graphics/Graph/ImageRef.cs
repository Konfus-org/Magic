using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.Graphics.Graph;

/// <summary>
/// An image of an <see cref="ImageKey"/> in the frame, as a pass's constants hand it to a shader: the 16 bytes of
/// <c>ImageRef</c> in <c>Core/Heap.slang</c>.
/// </summary>
/// <remarks>
/// Use it only in the frame and the view that it was given in. Declare it on the pass that uses it. <see cref="None"/>
/// is no image.
/// </remarks>
/// <param name="Table">The render graph's buffer that holds a row for each image of the frame.</param>
/// <param name="Slot">The image's row in <paramref name="Table"/>.</param>
/// <param name="Write">The number of the write in the view, from 1, or 0 for a read.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 16)]
public readonly record struct ImageRef(GpuBuffer Table, uint Slot, uint Write)
{
    public static ImageRef None => default;

    public bool IsNone => Table.IsNone;
}
