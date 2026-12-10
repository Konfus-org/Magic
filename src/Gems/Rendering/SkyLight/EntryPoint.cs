using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.SkyLight;

/// <summary>
/// The gem: its <see cref="Renderer"/> filters the sky cube into the light that the surfaces get from the sky, as Core's
/// <see cref="EnvironmentLight"/>, which a renderer reads.
/// </summary>
public sealed class EntryPoint(Assets assets, IGraphicsApi gpu) : Disposable, IGem
{
    public Renderer Renderer { get; } = new(assets, gpu);
}
