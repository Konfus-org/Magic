using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of the point, spot and rect lights of a view, which the draw feature makes for the surfaces feature.
/// </summary>
/// <remarks>
/// They are the constants that <c>ShadowMaps/Shadows.slang</c> reads. A pass that reads the constants reads the maps.
/// </remarks>
internal readonly record struct DrawnShadowMaps(GpuBuffer Constants);
