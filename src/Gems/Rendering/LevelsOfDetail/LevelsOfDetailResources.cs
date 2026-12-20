using Magic.Graphics.Api;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The textures and buffers that the gem makes.
/// </summary>
internal static class LevelsOfDetailResources
{
    public static readonly ResourceHandle<GpuBuffer> MeshLevels = new("Mesh levels");
}
