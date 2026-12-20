using System.Numerics;
using Magic.Graphics.Graph;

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
    /// Copied into and read by the CPU through <see cref="RenderGraph.ReadBackAsync"/>: host memory the GPU writes.
    /// </summary>
    Readback = 1 << 4,
}

/// <summary>
/// How to make a buffer: the resource it is, its size and usage.
/// </summary>
public readonly record struct BufferDescription(
    ResourceHandle<GpuBuffer> Id,
    long Bytes,
    BufferUsages Usage = BufferUsages.Storage
)
{
    /// <summary>
    /// The size up to which <see cref="CreateGrowing(ResourceHandle{GpuBuffer}, long, BufferUsages, long)"/> takes the power of two: 8 MiB.
    /// </summary>
    private const long FineGrowthBytes = 8 << 20;

    /// <summary>
    /// The name that a GPU debugger shows the buffer as.
    /// </summary>
    public string Name => Id.Name;

    /// <summary>
    /// Creates the description of a buffer whose rows come and go: its size is the power of two at or above
    /// <paramref name="bytes"/> and <paramref name="minBytes"/>, so that the buffer seldom grows. Above
    /// <see cref="FineGrowthBytes"/>, it is the first multiple of an eighth of that power of two at or above them.
    /// </summary>
    /// <remarks>
    /// When it grows or shrinks, Core copies the old contents into the new buffer. A power of two wastes up to half of
    /// a large pool, such as the vertices of the world's meshes; an eighth wastes less than a quarter. A small buffer
    /// whose rows change each frame, such as the lights, keeps the power of two, so that it is seldom made again.
    /// </remarks>
    public static BufferDescription CreateGrowing(
        ResourceHandle<GpuBuffer> id,
        long bytes,
        BufferUsages usage = BufferUsages.Storage,
        long minBytes = 256
    )
    {
        long size = Math.Max(bytes, minBytes);
        long power = (long)BitOperations.RoundUpToPowerOf2((ulong)size);
        if (power <= FineGrowthBytes)
            return new(id, power, usage);

        long step = power / 8;

        return new(id, (size + step - 1) / step * step, usage);
    }
}
