namespace Magic.Graphics.Api;

/// <summary>
/// A buffer or a texture, as a pass names what it reads or writes.
/// </summary>
public readonly record struct Resource(uint Id, bool IsTexture)
{
    public static implicit operator Resource(GpuBuffer buffer) => new(buffer.Id, false);

    public static implicit operator Resource(GpuTexture texture) => new(texture.Id, true);
}
