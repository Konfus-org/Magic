using System.Numerics;
using Magic.Graphics.Resources;

namespace Magic.Graphics.Api;

/// <summary>
/// What a buffer is for, which picks the memory it lives in and what commands may touch it.
/// </summary>
[Flags]
public enum BufferUsages : byte
{
    None = 0,

    /// <summary>
    /// Read and written by shaders through the heap. Device memory.
    /// </summary>
    Storage = 1 << 0,

    /// <summary>
    /// Bound as the index buffer of a draw.
    /// </summary>
    Index = 1 << 1,

    /// <summary>
    /// Holds the arguments of indirect dispatches and draws.
    /// </summary>
    Indirect = 1 << 2,

    /// <summary>
    /// Written by the CPU and copied from: host memory the GPU reads once.
    /// </summary>
    Upload = 1 << 3,

    /// <summary>
    /// Copied into and read by the CPU through <see cref="GpuResources.ReadBackAsync"/>: host memory the GPU writes.
    /// </summary>
    Readback = 1 << 4,
}

/// <summary>
/// How to make a buffer, and the name a GPU debugger shows it as.
/// </summary>
public readonly record struct BufferDescription(string Name, long Bytes, BufferUsages Usage = BufferUsages.Storage)
{
    /// <summary>
    /// Creates the description of a buffer whose rows come and go: its size is the power of two at or above
    /// <paramref name="bytes"/> and <paramref name="minBytes"/>, so that the buffer seldom grows.
    /// </summary>
    /// <remarks>
    /// When it grows, <see cref="GpuResources"/> copies the old contents into the new buffer.
    /// </remarks>
    public static BufferDescription CreateGrowing(
        string name,
        long bytes,
        BufferUsages usage = BufferUsages.Storage,
        long minBytes = 256
    ) => new(name, (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes, minBytes)), usage);
}
