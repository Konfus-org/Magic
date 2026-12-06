using System.ComponentModel;
using Magic.Configuration;

namespace Magic.GpuCulling;

/// <summary>
/// How the culling picks the level of detail of each instance.
/// </summary>
[Category("GpuCulling")]
public sealed class GpuCullingSettings : ISettings
{
    /// <summary>
    /// The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels
    /// nearer the camera.
    /// </summary>
    public float LodPixelError { get; set; } = 1;
}
