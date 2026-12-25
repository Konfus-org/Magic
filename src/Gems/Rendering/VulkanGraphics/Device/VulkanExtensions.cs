using System.Collections.Frozen;
using Magic.Graphics.Api;
using Magic.Media;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Device;

/// <summary>
/// Translates Core's GPU words into Vulkan's, with one pure function for each word.
/// </summary>
/// <remarks>
/// It covers formats, usages, and accesses with the stage, access and layout that each implies. It also throws for a
/// Vulkan call that must succeed.
/// </remarks>
internal static class VulkanExtensions
{
    // The engine's word for each format a swapchain may come in.
    private static readonly FrozenDictionary<VkFormat, GpuFormat> _windowFormats = new Dictionary<VkFormat, GpuFormat>
    {
        [VkFormat.R8G8B8A8Unorm] = GpuFormat.R8G8B8A8Unorm,
        [VkFormat.R8G8B8A8Srgb] = GpuFormat.R8G8B8A8Srgb,
        [VkFormat.B8G8R8A8Unorm] = GpuFormat.B8G8R8A8Unorm,
        [VkFormat.B8G8R8A8Srgb] = GpuFormat.B8G8R8A8Srgb,
        [VkFormat.A2B10G10R10UnormPack32] = GpuFormat.A2B10G10R10Unorm,
        [VkFormat.R16G16B16A16Sfloat] = GpuFormat.R16G16B16A16Sfloat,
    }.ToFrozenDictionary();

    extension(GpuFormat format)
    {
        public VkFormat ToVulkan() =>
            format switch
            {
                GpuFormat.Unknown => VkFormat.Undefined,
                GpuFormat.R8Unorm => VkFormat.R8Unorm,
                GpuFormat.R8G8Unorm => VkFormat.R8G8Unorm,
                GpuFormat.R8G8B8A8Unorm => VkFormat.R8G8B8A8Unorm,
                GpuFormat.R8G8B8A8Srgb => VkFormat.R8G8B8A8Srgb,
                GpuFormat.B8G8R8A8Unorm => VkFormat.B8G8R8A8Unorm,
                GpuFormat.B8G8R8A8Srgb => VkFormat.B8G8R8A8Srgb,
                GpuFormat.A2B10G10R10Unorm => VkFormat.A2B10G10R10UnormPack32,
                GpuFormat.R16G16Unorm => VkFormat.R16G16Unorm,
                GpuFormat.R16G16Sfloat => VkFormat.R16G16Sfloat,
                GpuFormat.R16G16B16A16Sfloat => VkFormat.R16G16B16A16Sfloat,
                GpuFormat.R32Sfloat => VkFormat.R32Sfloat,
                GpuFormat.D32Sfloat => VkFormat.D32Sfloat,
                GpuFormat.Bc7Unorm => VkFormat.Bc7UnormBlock,
                GpuFormat.Bc7Srgb => VkFormat.Bc7SrgbBlock,
                GpuFormat.Bc3Unorm => VkFormat.Bc3UnormBlock,
                GpuFormat.Bc4Unorm => VkFormat.Bc4UnormBlock,
                GpuFormat.Bc5Unorm => VkFormat.Bc5UnormBlock,
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "There is no such format."),
            };

        public VkImageAspectFlags ToAspect() => format.IsDepth ? VkImageAspectFlags.Depth : VkImageAspectFlags.Color;
    }

    extension(VkFormat format)
    {
        /// <summary>
        /// The engine's format for a swapchain's, or <see cref="GpuFormat.Unknown"/> for one the engine has no word
        /// for.
        /// </summary>
        public GpuFormat ToGpu() => _windowFormats.GetValueOrDefault(format, GpuFormat.Unknown);
    }

    extension(BufferUsages usage)
    {
        public VkBufferUsageFlags ToVulkan()
        {
            // Every buffer may be copied either way, so uploads and readbacks need nothing of their own.
            VkBufferUsageFlags flags = VkBufferUsageFlags.TransferSrc | VkBufferUsageFlags.TransferDst;
            if (usage.HasFlag(BufferUsages.Storage))
                flags |= VkBufferUsageFlags.StorageBuffer;

            if (usage.HasFlag(BufferUsages.Index))
                flags |= VkBufferUsageFlags.IndexBuffer;

            if (usage.HasFlag(BufferUsages.Indirect))
                flags |= VkBufferUsageFlags.IndirectBuffer;

            return flags;
        }
    }

    extension(TextureUsages usage)
    {
        public VkImageUsageFlags ToVulkan()
        {
            VkImageUsageFlags flags = VkImageUsageFlags.None;
            if (usage.HasFlag(TextureUsages.Sampled))
                flags |= VkImageUsageFlags.Sampled;

            if (usage.HasFlag(TextureUsages.Storage))
                flags |= VkImageUsageFlags.Storage;

            if (usage.HasFlag(TextureUsages.ColorTarget))
                flags |= VkImageUsageFlags.ColorAttachment;

            if (usage.HasFlag(TextureUsages.DepthTarget))
                flags |= VkImageUsageFlags.DepthStencilAttachment;

            if (usage.HasFlag(TextureUsages.CopySource))
                flags |= VkImageUsageFlags.TransferSrc;

            if (usage.HasFlag(TextureUsages.CopyDestination))
                flags |= VkImageUsageFlags.TransferDst;

            return flags;
        }
    }

    extension(TextureKind kind)
    {
        public VkImageType ToImageType() => kind == TextureKind.Texture3D ? VkImageType.Image3D : VkImageType.Image2D;

        public VkImageViewType ToViewType() =>
            kind == TextureKind.Texture3D ? VkImageViewType.Image3D : VkImageViewType.Image2D;
    }

    extension(TextureFilter filter)
    {
        public VkFilter ToVulkan() => filter == TextureFilter.Nearest ? VkFilter.Nearest : VkFilter.Linear;
    }

    extension(TextureWrap wrap)
    {
        public VkSamplerAddressMode ToVulkan() =>
            wrap switch
            {
                TextureWrap.Clamp => VkSamplerAddressMode.ClampToEdge,
                TextureWrap.Repeat => VkSamplerAddressMode.Repeat,
                TextureWrap.Mirror => VkSamplerAddressMode.MirroredRepeat,
                _ => throw new ArgumentOutOfRangeException(nameof(wrap), wrap, "There is no such wrap."),
            };
    }

    extension(CullMode cull)
    {
        public VkCullModeFlags ToVulkan() =>
            cull switch
            {
                CullMode.None => VkCullModeFlags.None,
                CullMode.Back => VkCullModeFlags.Back,
                _ => throw new ArgumentOutOfRangeException(nameof(cull), cull, "There is no such cull mode."),
            };
    }

    extension(TargetLoad load)
    {
        public VkAttachmentLoadOp ToVulkan() =>
            load switch
            {
                TargetLoad.Keep => VkAttachmentLoadOp.Load,
                TargetLoad.Clear => VkAttachmentLoadOp.Clear,
                TargetLoad.Discard => VkAttachmentLoadOp.DontCare,
                _ => throw new ArgumentOutOfRangeException(nameof(load), load, "There is no such load."),
            };
    }

    extension(BlendMode blend)
    {
        /// <summary>
        /// The blend state a mode means, colours premultiplied.
        /// </summary>
        public VkPipelineColorBlendAttachmentState ToBlendState() =>
            blend switch
            {
                BlendMode.Opaque => new(
                    false,
                    VkBlendFactor.One,
                    VkBlendFactor.Zero,
                    VkBlendOp.Add,
                    VkBlendFactor.One,
                    VkBlendFactor.Zero,
                    VkBlendOp.Add,
                    VkColorComponentFlags.All
                ),
                BlendMode.Alpha => new(
                    true,
                    VkBlendFactor.One,
                    VkBlendFactor.OneMinusSrcAlpha,
                    VkBlendOp.Add,
                    VkBlendFactor.One,
                    VkBlendFactor.OneMinusSrcAlpha,
                    VkBlendOp.Add,
                    VkColorComponentFlags.All
                ),
                _ => throw new ArgumentOutOfRangeException(nameof(blend), blend, "There is no such blend mode."),
            };
    }

    extension(GpuAccess access)
    {
        /// <summary>
        /// The stages that touch a resource under <paramref name="access"/>, and how.
        /// </summary>
        public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) ToStageAndAccess() =>
            access switch
            {
                GpuAccess.None => (VkPipelineStageFlags2.TopOfPipe, VkAccessFlags2.None),
                GpuAccess.ShaderRead => (
                    VkPipelineStageFlags2.AllGraphics | VkPipelineStageFlags2.ComputeShader,
                    VkAccessFlags2.ShaderSampledRead | VkAccessFlags2.ShaderStorageRead
                ),
                GpuAccess.ShaderWrite => (
                    VkPipelineStageFlags2.AllGraphics | VkPipelineStageFlags2.ComputeShader,
                    VkAccessFlags2.ShaderStorageRead | VkAccessFlags2.ShaderStorageWrite
                ),
                GpuAccess.ColorTarget => (
                    VkPipelineStageFlags2.ColorAttachmentOutput,
                    VkAccessFlags2.ColorAttachmentRead | VkAccessFlags2.ColorAttachmentWrite
                ),
                GpuAccess.DepthTarget => (
                    VkPipelineStageFlags2.EarlyFragmentTests | VkPipelineStageFlags2.LateFragmentTests,
                    VkAccessFlags2.DepthStencilAttachmentRead | VkAccessFlags2.DepthStencilAttachmentWrite
                ),
                GpuAccess.Indirect => (VkPipelineStageFlags2.DrawIndirect, VkAccessFlags2.IndirectCommandRead),
                GpuAccess.Index => (VkPipelineStageFlags2.VertexInput, VkAccessFlags2.IndexRead),
                GpuAccess.CopySource => (VkPipelineStageFlags2.AllTransfer, VkAccessFlags2.TransferRead),
                GpuAccess.CopyDestination => (VkPipelineStageFlags2.AllTransfer, VkAccessFlags2.TransferWrite),
                GpuAccess.Present => (VkPipelineStageFlags2.ColorAttachmentOutput, VkAccessFlags2.None),
                GpuAccess.HostRead => (VkPipelineStageFlags2.Host, VkAccessFlags2.HostRead),
                _ => throw new ArgumentOutOfRangeException(nameof(access), access, "There is no such access."),
            };
    }

    extension(VkResult result)
    {
        /// <summary>
        /// Throws if a call that the GPU cannot work without failed, and names <paramref name="what"/> it was to make.
        /// </summary>
        public void ThrowIfFailed(string what)
        {
            if (result != VkResult.Success)
                throw new InvalidOperationException($"Vulkan could not make {what}: {result}.");
        }
    }

    /// <summary>
    /// The layout an image is kept in under <paramref name="access"/>.
    /// </summary>
    // Not in an extension block: CA2208 takes the receiver of one for no parameter of a method that has others.
    public static VkImageLayout ToLayout(this GpuAccess access, bool isDepth) =>
        access switch
        {
            GpuAccess.None => VkImageLayout.Undefined,
            GpuAccess.ShaderRead => isDepth ? VkImageLayout.DepthReadOnlyOptimal : VkImageLayout.ShaderReadOnlyOptimal,
            GpuAccess.ShaderWrite => VkImageLayout.General,
            GpuAccess.ColorTarget => VkImageLayout.ColorAttachmentOptimal,
            GpuAccess.DepthTarget => VkImageLayout.DepthAttachmentOptimal,
            GpuAccess.Indirect => VkImageLayout.Undefined,
            GpuAccess.Index => VkImageLayout.Undefined,
            GpuAccess.CopySource => VkImageLayout.TransferSrcOptimal,
            GpuAccess.CopyDestination => VkImageLayout.TransferDstOptimal,
            GpuAccess.Present => VkImageLayout.PresentSrcKHR,
            GpuAccess.HostRead => VkImageLayout.Undefined,
            _ => throw new ArgumentOutOfRangeException(nameof(access), access, "There is no such access."),
        };
}
