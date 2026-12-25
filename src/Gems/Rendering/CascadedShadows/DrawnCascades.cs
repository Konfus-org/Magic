using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The maps of the sun's cascades of a view, which the draw step makes for the surfaces step: the constants that
/// <c>CascadedShadows/Cascades.slang</c> reads. A pass that reads the constants reads the maps.
/// </summary>
internal readonly record struct DrawnCascades(GpuBuffer Constants);
