using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>DrawConstants</c> in <c>Shading/Mesh.slang</c>: what each draw of a view reads.
/// </summary>
/// <remarks>
/// A gem that draws with more constants puts them after these, in the same buffer.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct DrawConstants
{
    public uint View;
    public uint World;

    /// <summary>
    /// The slots of the view's lists of draws, which the renderer's culling makes: the instance that each instance id
    /// of a draw draws.
    /// </summary>
    public uint InstanceSlots;
}
