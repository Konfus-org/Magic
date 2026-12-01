using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// The gem: Bevy's temporal anti-aliasing.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> jitters the views and resolves each view's lit picture with its history.
/// </remarks>
public sealed class EntryPoint(IGraphicsApi gpu, AssetManager assets) : Disposable, IGem
{
    public Renderer Renderer { get; } = new Renderer(gpu, assets);
}
