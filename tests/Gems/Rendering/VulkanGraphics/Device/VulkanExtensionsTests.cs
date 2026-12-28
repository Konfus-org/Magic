using System.Linq;
using Magic.Graphics.Api;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;
using Xunit;

namespace Magic.VulkanGraphics.Tests.Device;

/// <summary>
/// The words of Vulkan for the words of the engine.
/// </summary>
/// <remarks>
/// The tests go over each value of an enum, so a value that is added without its word in Vulkan fails.
/// </remarks>
public sealed class VulkanExtensionsTests
{
    [Fact]
    public void EachFormatHasItsOwnFormatInVulkan()
    {
        GpuFormat[] formats = Enum.GetValues<GpuFormat>();

        VkFormat[] made = [.. formats.Select(static format => format.ToVulkan())];

        Assert.Equal(formats.Length, made.Distinct().Count());
    }

    [Theory]
    [InlineData(VkFormat.R8G8B8A8Unorm)]
    [InlineData(VkFormat.R8G8B8A8Srgb)]
    [InlineData(VkFormat.B8G8R8A8Unorm)]
    [InlineData(VkFormat.B8G8R8A8Srgb)]
    [InlineData(VkFormat.A2B10G10R10UnormPack32)]
    [InlineData(VkFormat.R16G16B16A16Sfloat)]
    public void AFormatOfAWindowComesBackAsItself(VkFormat format)
    {
        GpuFormat known = format.ToGpu();

        Assert.Equal(format, known.ToVulkan());
    }

    [Fact]
    public void AFormatThatNoWindowHasIsUnknown()
    {
        GpuFormat known = VkFormat.R5G6B5UnormPack16.ToGpu();

        Assert.Equal(GpuFormat.Unknown, known);
    }

    [Fact]
    public void OnlyAnAccessThatWritesHasAWriteInVulkan()
    {
        const VkAccessFlags2 Writes =
            VkAccessFlags2.ShaderStorageWrite
            | VkAccessFlags2.ColorAttachmentWrite
            | VkAccessFlags2.DepthStencilAttachmentWrite
            | VkAccessFlags2.TransferWrite;
        GpuAccess[] accesses = Enum.GetValues<GpuAccess>();

        IEnumerable<GpuAccess> writing = accesses.Where(static access =>
            (access.ToStageAndAccess().Access & Writes) != 0
        );

        Assert.Equal(accesses.Where(static access => access.IsWrite()), writing);
    }

    [Theory]
    [InlineData(false, VkImageLayout.ShaderReadOnlyOptimal)]
    [InlineData(true, VkImageLayout.DepthReadOnlyOptimal)]
    public void AShaderReadsADepthInALayoutOfItsOwn(bool isDepth, VkImageLayout layout)
    {
        VkImageLayout made = GpuAccess.ShaderRead.ToLayout(isDepth);

        Assert.Equal(layout, made);
    }

    [Fact]
    public void EachAccessThatWritesATextureHasItsOwnLayout()
    {
        GpuAccess[] writes = [.. Enum.GetValues<GpuAccess>().Where(static access => access.IsWrite())];

        VkImageLayout[] layouts = [.. writes.Select(static access => access.ToLayout(false))];

        Assert.Equal(writes.Length, layouts.Except([VkImageLayout.Undefined]).Count());
    }

    [Fact]
    public void TheUsagesOfABufferAddUp()
    {
        VkBufferUsageFlags flags = (BufferUsages.Storage | BufferUsages.Indirect).ToVulkan();

        Assert.Equal(
            VkBufferUsageFlags.StorageBuffer
                | VkBufferUsageFlags.IndirectBuffer
                | VkBufferUsageFlags.TransferSrc
                | VkBufferUsageFlags.TransferDst,
            flags
        );
    }

    [Fact]
    public void TheUsagesOfATextureAddUp()
    {
        VkImageUsageFlags flags = (TextureUsages.Sampled | TextureUsages.DepthTarget).ToVulkan();

        Assert.Equal(VkImageUsageFlags.Sampled | VkImageUsageFlags.DepthStencilAttachment, flags);
    }

    [Fact]
    public void AFailedCallThrowsWithWhatWasNotMade()
    {
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(static () =>
            VkResult.ErrorOutOfDeviceMemory.ThrowIfFailed("the heap")
        );

        Assert.Equal("Vulkan did not make the heap: ErrorOutOfDeviceMemory.", thrown.Message);
    }
}
