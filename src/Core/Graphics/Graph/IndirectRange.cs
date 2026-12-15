namespace Magic.Graphics.Graph;

/// <summary>
/// One range of indirect draws of <see cref="DrawPass.DrawIndirectCount"/> or
/// <see cref="DrawPass.DrawIndexedIndirectCount"/>: the byte offset of its arguments, the byte offset of its count, and
/// its most draws.
/// </summary>
public readonly record struct IndirectRange(ulong ArgumentsOffset, ulong CountOffset, uint MaxDraws);
