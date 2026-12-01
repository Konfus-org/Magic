using System.ComponentModel;
using Magic.Configuration;

namespace Magic.Impostors;

/// <summary>
/// Which meshes get impostors, and the size of a view of their atlases.
/// </summary>
[Category("Impostors")]
public sealed class ImpostorsSettings : ISettings
{
    /// <summary>
    /// The texels along each side of one view of an atlas. An instance draws as its impostor once its bounding sphere
    /// is fewer pixels across than this, so the impostor is never magnified. Godot-Octahedral-Impostors' default is
    /// 256: an atlas of 4096 texels over 16 views.
    /// </summary>
    public int FrameTexels { get; set; } = 128;

    /// <summary>
    /// The instances that must draw a mesh before it gets an impostor, which costs three atlases of 16 views a side.
    /// </summary>
    public int MinInstances { get; set; } = 64;
}
