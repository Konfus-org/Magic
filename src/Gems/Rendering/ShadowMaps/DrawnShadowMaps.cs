using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of a view, which the draw step makes for the surfaces step: the constants that
/// <c>ShadowMaps/Shadows.slang</c> reads, with the cascades of the directional light. A pass that reads the maps
/// reads them.
/// </summary>
public readonly record struct DrawnShadowMaps(GpuBuffer Constants);
