using Magic.VulkanGraphics.Pipelines;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// A resource that a frame destroyed, to free once the frame has run: a <see cref="VulkanBuffer"/>,
/// <see cref="VulkanTexture"/> or <see cref="VulkanPipeline"/>, with the id it held.
/// </summary>
/// <remarks>
/// A pipeline has no id.
/// </remarks>
internal readonly record struct Trash(uint Id, object Resource);
