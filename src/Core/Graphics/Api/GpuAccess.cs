using Magic.Graphics.Graph;

namespace Magic.Graphics.Api;

/// <summary>
/// How a pass touches a resource, from which the GPU provider picks the barrier and image layout between two passes.
/// </summary>
public enum GpuAccess : byte
{
    /// <summary>
    /// Not touched yet, or its contents not needed: what a texture is in before its first use, and what the window's
    /// target is in as a frame begins.
    /// </summary>
    None,

    /// <summary>
    /// Read by shaders, sampled or loaded.
    /// </summary>
    ShaderRead,

    /// <summary>
    /// Written, and maybe read, by shaders: a storage buffer or image.
    /// </summary>
    ShaderWrite,

    /// <summary>
    /// Drawn into as a colour target.
    /// </summary>
    ColorTarget,

    /// <summary>
    /// Drawn into as the depth target.
    /// </summary>
    DepthTarget,

    /// <summary>
    /// Read as the arguments of an indirect dispatch or draw.
    /// </summary>
    Indirect,

    /// <summary>
    /// Read as the index buffer of a draw.
    /// </summary>
    Index,

    CopySource,

    CopyDestination,

    /// <summary>
    /// Handed to the window at the frame's end.
    /// </summary>
    Present,

    /// <summary>
    /// Read by the CPU, through <see cref="RenderGraph.ReadBackAsync"/>.
    /// </summary>
    HostRead,
}

public static class GpuAccessExtensions
{
    extension(GpuAccess access)
    {
        /// <summary>
        /// Whether two uses of a resource as <paramref name="access"/> need no barrier between them: a read that leaves
        /// the resource and its layout as they are.
        /// </summary>
        /// <remarks>
        /// A write after a write still needs a barrier, so that the second sees the first.
        /// </remarks>
        public bool IsSharedRead() =>
            access is GpuAccess.ShaderRead or GpuAccess.Indirect or GpuAccess.Index or GpuAccess.CopySource;

        /// <summary>
        /// Whether a use of a resource as <paramref name="access"/> can change its contents.
        /// </summary>
        public bool IsWrite() =>
            access
                is GpuAccess.ShaderWrite
                    or GpuAccess.ColorTarget
                    or GpuAccess.DepthTarget
                    or GpuAccess.CopyDestination;
    }
}
