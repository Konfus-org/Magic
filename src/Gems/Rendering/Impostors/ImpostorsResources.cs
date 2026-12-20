using Magic.Graphics.Api;

namespace Magic.Impostors;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class ImpostorsResources
{
    public static readonly ResourceHandle<GpuBuffer> ImpostorBakeConstants = new("Impostor bake constants");

    public static readonly ResourceHandle<GpuTexture> ImpostorBakeDepth = new("Impostor bake depth");

    public static readonly ResourceHandle<GpuBuffer> ImpostorBakeView = new("Impostor bake view");

    public static readonly ResourceHandle<GpuBuffer> ImpostorTable = new("Impostor table");

    public static readonly ResourceHandle<GpuBuffer> ImpostorTexels = new("Impostor texels");

    public static readonly ResourceHandle<GpuTexture> ImpostorBakeAlbedo = new("Impostor bake albedo");

    public static readonly ResourceHandle<GpuTexture> ImpostorBakeNormalDepth = new("Impostor bake normal depth");

    public static readonly ResourceHandle<GpuTexture> ImpostorBakeOrm = new("Impostor bake ORM");
}
