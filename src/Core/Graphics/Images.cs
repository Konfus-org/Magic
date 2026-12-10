using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics;

/// <summary>
/// An image of each view that one gem declares, other gems write in their passes, and a gem reads.
/// </summary>
/// <remarks>
/// <para>
/// Each gem that uses the image uses the same key. <see cref="RenderGraph.Write"/> gives a pass the image to write, and
/// <see cref="RenderGraph.Read"/> gives a pass the image to read. A shader reads and writes it through
/// <c>ImageRef</c> of <c>Core/Heap.slang</c>.
/// </para>
/// <para>
/// The first write of a frame overwrites the image, and each later write multiplies into it, so nothing clears it. An
/// image that no pass writes in a frame is not made, and each read of it gives <see cref="Default"/>.
/// </para>
/// </remarks>
/// <param name="Name">The image's name, unique among the keys, which a GPU debugger shows.</param>
/// <param name="Format">The format of its texels. A shader writes it as a storage image.</param>
/// <param name="Default">What a read gives when no pass writes the image in the frame.</param>
public readonly record struct ImageKey(string Name, GpuFormat Format, Vector4 Default)
{
    /// <summary>
    /// How many layers the image holds at each texel. An image of more than one layer is a
    /// <see cref="TextureKind.Texture3D"/> with a slice for each layer.
    /// </summary>
    public int Layers { get; init; } = 1;
}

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
[StructLayout(LayoutKind.Sequential, Size = 16)]
public readonly record struct ImageRef(GpuBuffer Table, uint Slot, uint Write)
{
    public static ImageRef None => default;

    public bool IsNone => Table.IsNone;
}

/// <summary>
/// A pass's use of an image: its index among the view's images, and the number of the write, or 0 for a read.
/// </summary>
internal readonly record struct ImageUse(int Image, uint Write);

/// <summary>
/// The row of an image in the render graph's table, as <c>ImageRef</c> of <c>Core/Heap.slang</c> reads it.
/// </summary>
/// <param name="Default">What a read gives when <paramref name="Texture"/> is 0.</param>
/// <param name="Texture">The image's texture, or 0 when no pass writes it in the frame.</param>
/// <param name="FirstWrite">The number of the write that runs first, which overwrites the image.</param>
/// <param name="Layers">The image's layers. More than one is a 3D texture.</param>
/// <param name="Earlier">A bit for each write, by its number, that runs after the write that runs first.</param>
[StructLayout(LayoutKind.Sequential, Size = 32)]
internal readonly record struct ImageRow(Vector4 Default, uint Texture, uint FirstWrite, uint Layers, uint Earlier);
