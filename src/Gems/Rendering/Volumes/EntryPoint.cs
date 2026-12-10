using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Volumes;

/// <summary>
/// The gem: its <see cref="Renderer"/> applies the point effects of the world's volumes to the surfaces of each view.
/// </summary>
/// <remarks>
/// Makes the gem's parts.
/// </remarks>
public sealed class EntryPoint(IGraphicsApi gpu, GpuMaterials materials, Assets assets) : Disposable, IGem
{
    public Renderer Renderer { get; } = new Renderer(gpu, materials, assets);
}
