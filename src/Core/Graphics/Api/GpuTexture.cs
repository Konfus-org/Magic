namespace Magic.Graphics.Api;

/// <summary>
/// A texture by its place in the bindless heap.
/// </summary>
/// <remarks>
/// One id reaches it however a shader reads it. A shader can sample it, or read it as a storage image per level.
/// <see cref="None"/> is no texture.
/// </remarks>
public readonly record struct GpuTexture(uint Id)
{
    public static GpuTexture None => default;

    public bool IsNone => Id == 0;
}
