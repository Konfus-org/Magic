using Magic.Graphics.Api;

namespace Magic.Impostors;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class ImpostorsResources
{
    public static readonly ResourceHandle<GpuTexture> BakeAlbedo = new("Impostor bake albedo");

    public static readonly ResourceHandle<GpuTexture> BakeDepth = new("Impostor bake depth");

    public static readonly ResourceHandle<GpuBuffer> BakeImpostorConstants = new("Bake impostor constants");

    public static readonly ResourceHandle<GpuTexture> BakeNormalDepth = new("Impostor bake normal depth");

    public static readonly ResourceHandle<GpuTexture> BakeOrm = new("Impostor bake ORM");

    public static readonly ResourceHandle<GpuBuffer> BakeView = new("Impostor bake view");

    public static readonly ResourceHandle<GpuBuffer> Table = new("Impostor table");

    public static readonly ResourceHandle<GpuBuffer> Texels = new("Impostor texels");
}
