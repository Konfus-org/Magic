namespace Magic.VulkanGraphics.Heap;

// A resource that a frame destroyed, to free once the frame has run: a VulkanBuffer,
// VulkanTexture or VulkanPipeline, with the id it held.
// A pipeline has no id.
internal readonly record struct Trash(uint Id, object Resource);
