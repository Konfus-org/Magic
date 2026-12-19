using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Media;
using Magic.Projects;

namespace Magic.Bridge;

public sealed class EntryPoint(BridgeSettings settings, App app, Assets assets, IGraphicsApi gpu) : IGem, IDisposable
{
    public BridgeSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new(settings, app, assets, gpu);

    public void Dispose() => Renderer.Dispose();
}
