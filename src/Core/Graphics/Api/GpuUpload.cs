namespace Magic.Graphics.Api;

/// <summary>
/// Room in this frame's staging ring to write into, and the buffer and offset that a copy command reads it from.
/// </summary>
/// <remarks>
/// Use it only in the frame that it was begun in.
/// </remarks>
public readonly ref struct GpuUpload(GpuBuffer buffer, ulong offset, Span<byte> bytes)
{
    public ulong Offset { get; } = offset;

    public GpuBuffer Buffer { get; } = buffer;

    public Span<byte> Bytes { get; } = bytes;
}
