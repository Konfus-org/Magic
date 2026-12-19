using System.ComponentModel;
using Magic.Projects;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// How much smaller than its output each view draws.
/// </summary>
[Category("TemporalAntiAliasing")]
public sealed class TemporalAntiAliasingSettings : ISettings
{
    /// <summary>
    /// How much smaller than its output a view draws, on each axis, 1 or more: Filament's
    /// <c>TemporalAntiAliasingOptions.upscaling</c>. At 1.5 a view shades 44 % of the output's pixels, at 2 it shades
    /// 25 %. With this gem, it takes the place of <c>ViewSettings.RenderScale</c>.
    /// </summary>
    public float Upscaling { get; set; } = 2f;
}
