using System.Collections.Immutable;
using System.Numerics;
using Magic.Assets;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;

namespace Magic.ForwardRendering;

/// <summary>
/// What the game thread hands the render thread each frame: the cameras, the renderers, the lights and the sky of the
/// world, .
/// </summary>
/// <remarks>
/// The lists are reused from frame to frame, as a <see cref="Threading.Mailbox{T}"/> reuses its values.
/// </remarks>
internal sealed class SceneFrame
{
    public List<(Transform Transform, Camera Camera)> Cameras { get; } = [];

    public List<(Transform Transform, PointLight Light)> PointLights { get; } = [];

    public List<(Transform Transform, SpotLight Light)> SpotLights { get; } = [];

    public List<(Transform Transform, DirectionalLight Light)> DirectionalLights { get; } = [];

    /// <summary>
    /// Each <see cref="Volume"/> that holds a <see cref="SkyOcclusionVolume"/>.
    /// </summary>
    public List<(Transform Transform, Volume Volume, SkyOcclusionVolume Sky)> SkyVolumes { get; } = [];

    public Sky? Sky { get; private set; }

    public float CoverOpacity { get; private set; }

    public ImmutableArray<Handle<Domain>> Domains { get; private set; } = [];

    public uint FrameIndex { get; private set; }

    /// <summary>
    /// Fills the frame from the world, whole.
    /// </summary>
    public void Fill(in Frame frame, Worlds.World world)
    {
        FrameIndex = frame.Index;
        CoverOpacity = world.CoverOpacity;
        Domains = world.Domains;
        Cameras.Clear();
        PointLights.Clear();
        SpotLights.Clear();
        DirectionalLights.Clear();
        SkyVolumes.Clear();
        Sky = null;
        foreach (EcsChunk<Transform, Camera> chunk in world.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Cameras.Add((chunk.First[i], chunk.Second[i]));
            }
        }

        foreach (EcsChunk<Transform, PointLight> chunk in world.Query<Transform, PointLight>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                PointLights.Add((chunk.First[i], chunk.Second[i]));
            }
        }

        foreach (EcsChunk<Transform, SpotLight> chunk in world.Query<Transform, SpotLight>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                SpotLights.Add((chunk.First[i], chunk.Second[i]));
            }
        }

        foreach (EcsChunk<Transform, DirectionalLight> chunk in world.Query<Transform, DirectionalLight>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                DirectionalLights.Add((chunk.First[i], chunk.Second[i]));
            }
        }

        foreach (EcsChunk<Transform, Volume> chunk in world.Query<Transform, Volume>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (world.Has<SkyOcclusionVolume>(chunk.Entities[i]))
                    SkyVolumes.Add((chunk.First[i], chunk.Second[i], world.Get<SkyOcclusionVolume>(chunk.Entities[i])));
            }
        }

        foreach (EcsChunk<Sky> chunk in world.Query<Sky>())
        {
            if (chunk.First.Length > 0)
                Sky = chunk.First[0];
        }
    }
}

/// <summary>
/// One renderer of the world: its entity, where it is, and what it draws.
/// </summary>
internal readonly record struct RendererItem(Entity Entity, Matrix4x4 WorldFromLocal, Ecs.Components.Renderer Renderer);
