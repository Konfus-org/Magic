using Magic.Graphics.Api;
using Magic.VulkanGraphics.Frames;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// One transient texture: its id and place for each frame in flight, its last use in the frame being placed, and its
/// held lifetime.
/// </summary>
internal sealed class Transient(TextureDescription description, int number)
{
    public TextureDescription Description { get; } = description;

    // The order in which the transients were made.
    public int Number { get; } = number;

    public uint[] Ids { get; } = new uint[VulkanFrames.InFlight];

    // The offset in the block of each frame's image, or null when the image is not placed.
    public ulong?[] Places { get; } = new ulong?[VulkanFrames.InFlight];

    public VkMemoryRequirements Requirements { get; set; }

    public ulong Asked { get; set; }

    // The last batch of the frame being placed that uses the texture; -1 when none does.
    public int Last { get; set; }

    // The texture's offset in the block, from the last placement.
    public ulong Offset { get; set; }

    // The first batch of the union of the texture's lifetimes since it was made.
    public int HeldFirst { get; set; } = int.MaxValue;

    // The last batch of the union of the texture's lifetimes since it was made.
    public int HeldLast { get; set; } = -1;

    public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) LastUse { get; set; }

    // The offset of the last failure to place the texture, which the log has; null after the texture is placed.
    public ulong? FailedOffset { get; set; }
}
