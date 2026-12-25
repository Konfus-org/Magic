using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Output;

/// <summary>
/// The twin of <c>EncodeOutputConstants</c> in <c>Core/Output.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct EncodeOutputConstants
{
    public uint Source;
    public uint Sampler;
    public uint Mode;
    public float Near;
    public uint ColorBits;
    public uint IsDithered;
    public uint PaletteCount;
    public float PaletteStep;
    public PaletteColors Palette;
}

/// <summary>
/// The colours of a palette, each encoded for the screen, in red, green and blue.
/// </summary>
[InlineArray(Capacity)]
internal struct PaletteColors
{
    public const int Capacity = 64;

    private Vector4 _first;
}
