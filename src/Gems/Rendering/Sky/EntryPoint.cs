using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Resources;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Sky;

/// <summary>
/// The gem: its <see cref="Renderer"/> draws the world's sky with Godot's ProceduralSkyMaterial, behind each view and
/// into the sky cube. It filters the sky cube into the light that the surfaces get from the sky, as the
/// <see cref="EnvironmentLight"/> that the renderer reads.
/// </summary>
public sealed class EntryPoint(Assets assets, GpuResources gpu, IEcs ecs) : Disposable, IGem
{
    public SkyState State { get; } = new SkyState(ecs);

    public Renderer Renderer { get; } = new(assets, gpu);
}
