using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Impostors;

/// <summary>
/// The gem: its <see cref="Renderer"/> bakes the octahedral impostors of the meshes that many instances draw, as its
/// <see cref="Settings"/> say, and gives the forward renderer the shaders that draw them far away.
/// </summary>
public sealed class EntryPoint(ImpostorsSettings settings, AssetManager assets, IGraphicsApi gpu) : Disposable, IGem
{
    /// <summary>
    /// Which meshes get impostors, and the size of their views. Game thread.
    /// </summary>
    public ImpostorsSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new(settings, assets, gpu);
}
