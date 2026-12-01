using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.SkyLight;

/// <summary>
/// The gem: its <see cref="Renderer"/> filters the sky cube into the light that the surfaces get from the sky, and the
/// forward renderer reads it.
/// </summary>
public sealed class EntryPoint(AssetManager assets, IGraphicsApi gpu) : Disposable, IGem
{
    public Renderer Renderer { get; } = new(assets, gpu);
}
