using System.Runtime.InteropServices;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>GpuShadowLight</c> in <c>ShadowMaps/Shadows.slang</c>: the maps of one clustered light.
/// </summary>
/// <remarks>
/// The six cube faces of a point or rect light are in Bevy's order (+X, -X, +Y, -Y, +Z, -Z), and a spot light's map
/// is the first. A light with no map has none.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuShadowLight
{
    public CubeFaceMaps Faces;
}
