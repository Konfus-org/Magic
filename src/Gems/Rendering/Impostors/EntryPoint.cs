using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Impostors;

/// <summary>
/// The gem: its <see cref="Renderer"/> bakes the octahedral impostors of the meshes that many instances draw, and gives
/// the forward renderer the shaders that draw them far away.
/// </summary>
public sealed class EntryPoint(Assets assets, IGraphicsApi gpu) : Disposable, IGem
{
    public Renderer Renderer { get; } = new(assets, gpu);
}
