using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The light of the environment, filtered, which a gem makes: the constants that
/// <c>DeferredRendering/EnvironmentLight.slang</c> reads. A pass that shades with it reads them.
/// </summary>
public readonly record struct EnvironmentLight(GpuBuffer Constants);
