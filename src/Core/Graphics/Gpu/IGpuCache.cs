using Magic.Graphics.Api;

namespace Magic.Graphics.Gpu;

/// <summary>
/// A cache of assets on the GPU, as <see cref="Resources.Reload"/> sees each of them.
/// </summary>
internal interface IGpuCache
{
    /// <summary>
    /// Loads the asset with <paramref name="id"/> again, as its file changed, when the cache holds it.
    /// </summary>
    void Reload(ulong id);

    /// <summary>
    /// The state of the asset with <paramref name="id"/> on the GPU, or null when the cache does not hold it.
    /// </summary>
    GpuState? GetState(ulong id);
}
