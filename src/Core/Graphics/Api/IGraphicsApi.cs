using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.Graphics.Api;

/// <summary>
/// The GPU, as a provider gem gives it to Core: it makes and destroys resources in one bindless heap, and runs one
/// <see cref="GpuCommands"/> a frame, submitted whole.
/// </summary>
/// <remarks>
/// Only Core calls it. Gems record their work on <see cref="RenderGraph"/> and ask it for their resources. Core keeps
/// each one by name and destroys it when no frame asks for it. Call members on the render thread, unless a member says
/// otherwise.
/// </remarks>
public interface IGraphicsApi
{
    /// <summary>
    /// The window's image for this frame, to draw into until <see cref="Present"/> shows it.
    /// </summary>
    /// <remarks>
    /// It is a new texture each frame, and <see cref="GpuTexture.None"/> when headless or while the window is
    /// minimised.
    /// </remarks>
    GpuTexture WindowTarget { get; }

    TextureDescription GetDescription(GpuTexture texture);

    /// <summary>
    /// Makes a texture.
    /// </summary>
    /// <remarks>
    /// Its heap id is known at once, to write into constants.
    /// </remarks>
    Result<GpuTexture> CreateTexture(in TextureDescription description);

    /// <summary>
    /// Makes a buffer.
    /// </summary>
    /// <remarks>
    /// Its heap id is known at once, to write into constants.
    /// </remarks>
    Result<GpuBuffer> CreateBuffer(in BufferDescription description);

    /// <summary>
    /// Makes a sampler.
    /// </summary>
    /// <remarks>
    /// It lives until the provider shuts down: a sampler is small, and a material row holds its id.
    /// </remarks>
    Result<GpuSampler> CreateSampler(in SamplerDescription description);

    /// <summary>
    /// Destroys <paramref name="texture"/> after the frame that records now finishes on the GPU.
    /// </summary>
    /// <remarks>
    /// Its handle is gone at once.
    /// </remarks>
    void Destroy(GpuTexture texture);

    /// <inheritdoc cref="Destroy(GpuTexture)"/>
    void Destroy(GpuBuffer buffer);

    /// <summary>
    /// Copies the first <paramref name="bytes"/> of <paramref name="from"/> into <paramref name="to"/>, before this
    /// frame's passes.
    /// </summary>
    void Copy(GpuBuffer from, GpuBuffer to, long bytes);

    /// <summary>
    /// Gets the transient texture under the description's name: a texture that lives inside the frame, in memory that
    /// the provider shares between the transient textures whose passes do not overlap.
    /// </summary>
    /// <remarks>
    /// The provider keeps it by name, as its place in the shared memory comes from the frame's passes. One that no
    /// frame asked for in a few frames is destroyed.
    /// </remarks>
    Result<GpuTexture> TryGetTransientTexture(in TextureDescription description);

    /// <summary>
    /// Whether <paramref name="shader"/> is built for this GPU.
    /// </summary>
    /// <remarks>
    /// The first ask starts to compile it. A compute entry is built into its pipeline; a vertex or pixel entry is
    /// compiled. While a shader is built again after <see cref="Reload"/>, it is <see cref="GpuState.Reloading"/>.
    /// </remarks>
    GpuState GetState(in ShaderEntry shader);

    /// <summary>
    /// Builds again what was built from the asset with the id <paramref name="asset"/>, as its file changed: each
    /// shader whose module or type argument it is.
    /// </summary>
    /// <remarks>
    /// What was built before stays in use until the new one is ready, and when the new one fails. An asset that nothing
    /// was built from changes nothing.
    /// </remarks>
    void Reload(ulong asset);

    /// <summary>
    /// Whether <see cref="Present"/> leaves <paramref name="pass"/> out because its shaders or its pipeline are not
    /// built, so that Core can tell it before it makes the image table.
    /// </summary>
    /// <remarks>
    /// It starts the builds that the pass needs. A draw pass that only clears its targets is not left out: its targets
    /// hold the clear.
    /// </remarks>
    bool IsLeftOut(in GpuPass pass);

    /// <summary>
    /// Gets room for <paramref name="bytes"/> in this frame's staging ring, to fill and copy from in this frame's
    /// commands.
    /// </summary>
    /// <remarks>
    /// Gives <c>default</c>, with <see cref="GpuBuffer.None"/> and no bytes, when the ring cannot grow to hold them.
    /// </remarks>
    GpuUpload BeginUpload(int bytes);

    /// <summary>
    /// Reads the bytes of a <see cref="BufferUsages.Readback"/> buffer after the frame recorded at the call finishes on
    /// the GPU.
    /// </summary>
    /// <remarks>
    /// Any thread.
    /// </remarks>
    Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    );

    /// <summary>
    /// Submits the frame's passes, shows the window's image and begins the next frame.
    /// </summary>
    /// <remarks>
    /// Only Core calls it. The next frame waits for the frame two before it.
    /// </remarks>
    /// <param name="commands">The frame's passes.</param>
    /// <param name="isLeftOut">
    /// Where the provider tells Core which passes wrote nothing, by the index of each pass in
    /// <paramref name="commands"/>. Each is false at the call. The provider sets true for a pass that it left out of
    /// the frame, such as a pass whose shaders are not built, and for a draw pass that only cleared its targets.
    /// </param>
    void Present(in GpuCommands commands, Span<bool> isLeftOut);
}
