using System.Numerics;
using Magic.Graphics.Api;

namespace Magic.Graphics.Graph;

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
/// <param name="Handle">The image's texture, whose name a GPU debugger shows. Each key has its own.</param>
/// <param name="Format">The format of its texels. A shader writes it as a storage image.</param>
/// <param name="Default">What a read gives when no pass writes the image in the frame.</param>
public readonly record struct ImageKey(ResourceHandle<GpuTexture> Handle, GpuFormat Format, Vector4 Default)
{
    /// <summary>
    /// How many layers the image holds at each texel.
    /// </summary>
    /// <remarks>
    /// An image of more than one layer is a <see cref="TextureKind.Texture3D"/> with a slice for each layer.
    /// </remarks>
    public int LayerCount { get; init; } = 1;
}
