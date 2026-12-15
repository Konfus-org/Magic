using Magic.Graphics.Graph;

namespace Magic.Graphics.Api;

/// <summary>
/// Which command a <see cref="GpuCommand"/> is.
/// </summary>
/// <remarks>
/// The method of <see cref="RenderGraph"/>, <see cref="ComputePass"/> or <see cref="DrawPass"/> that records a kind
/// shows the fields it reads.
/// </remarks>
public enum GpuCommandKind : byte
{
    PushConstants,
    Dispatch,
    DispatchIndirect,
    SetScissor,
    BindIndexBuffer,
    DrawIndexed,
    DrawIndirectCount,
    CopyBuffer,
    CopyBufferToTexture,
    CopyTextureToBuffer,
    BlitTexture,
    CopyTexture,
    FillBuffer,
    DispatchThreads,
    DrawIndexedIndirectCount,
    Draw,
}

/// <summary>
/// One command, as plain fields that each <see cref="GpuCommandKind"/> reads its own way.
/// </summary>
/// <remarks>
/// The fields are two resource ids, two byte offsets, a size, four numbers and a block of constants.
/// </remarks>
public readonly record struct GpuCommand
{
    public required GpuCommandKind Kind { get; init; }

    public uint Id { get; init; }

    public uint Id2 { get; init; }

    public ulong Offset { get; init; }

    public ulong Offset2 { get; init; }

    public ulong Size { get; init; }

    public uint X { get; init; }

    public uint Y { get; init; }

    public uint Z { get; init; }

    public uint W { get; init; }

    public GpuConstants Constants { get; init; }
}
