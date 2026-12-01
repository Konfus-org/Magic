using System.ComponentModel;
using System.Numerics;
using Magic.Assets;
using Magic.Configuration;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ForwardRendering;

/// <summary>
/// The gem: the clustered forward renderer, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> keeps the world on the GPU and draws each view. <see cref="State"/> tells a tool what lights
/// the world.
/// </remarks>
public sealed class EntryPoint(
    ForwardRenderingSettings settings,
    IShaderCompiler compiler,
    IGraphicsApi gpu,
    AssetManager assets,
    IFileSystem files,
    EventCoordinator events,
    World world,
    DebugViews debugViews
) : Disposable, IGem
{
    private readonly World _world = world;

    /// <summary>
    /// The size of the picture, the exposure and the debug views. Game thread.
    /// </summary>
    public ForwardRenderingSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new Renderer(settings, compiler, gpu, assets, files, events, debugViews);

    public RendererState State { get; } = new RendererState(world);

    public void LateUpdate(in Frame frame) => Renderer.Publish(frame, _world);

    protected override void Dispose(bool disposing)
    {
        if (IsDisposed)
            return;

        if (disposing)
            Renderer.Dispose();

        base.Dispose(disposing);
    }
}

/// <summary>
/// The light that lights the world, as a tool reads it: the direction towards it, its colour times its lux, and what
/// it is to the sky.
/// </summary>
public readonly record struct SunLight(Vector3 Towards, Vector3 Illuminance, DirectionalLightMode Mode);

/// <summary>
/// What the renderer tells the console about the world. Game thread.
/// </summary>
[Category("ForwardRendering")]
public sealed class RendererState : IRuntimeState
{
    private readonly IEcs _ecs;

    internal RendererState(IEcs ecs) => _ecs = ecs;

    /// <summary>
    /// The directional light that lights the world, as the renderer picks it. A tool that lights the same scene reads
    /// <c>query ForwardRendering.Sun</c>. With no directional light, it has no light and no direction.
    /// </summary>
    public SunLight Sun
    {
        get
        {
            List<(Transform, DirectionalLight)> lights = [];
            foreach (EcsChunk<Transform, DirectionalLight> chunk in _ecs.Query<Transform, DirectionalLight>())
            {
                for (int i = 0; i < chunk.Entities.Length; i++)
                {
                    lights.Add((chunk.First[i], chunk.Second[i]));
                }
            }

            if (Lights.PickSun(lights) is not { } sun)
                return new SunLight(Vector3.Zero, Vector3.Zero, DirectionalLightMode.Default);

            return new SunLight(sun.DirectionToLight, sun.Illuminance, sun.Mode);
        }
    }

    /// <summary>
    /// What the sky's light is multiplied by: the <see cref="Sky.Brightness"/> of the world's sky, or 1 with no sky.
    /// A tool reads <c>query ForwardRendering.SkyBrightness</c>.
    /// </summary>
    public float SkyBrightness
    {
        get
        {
            foreach (EcsChunk<Sky> chunk in _ecs.Query<Sky>())
            {
                if (chunk.First.Length > 0)
                    return chunk.First[0].Brightness;
            }

            return 1;
        }
    }
}
