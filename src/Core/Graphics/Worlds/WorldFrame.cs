using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Worlds;

namespace Magic.Graphics.Worlds;

/// <summary>
/// What the game thread hands the render thread each frame: the cameras, the renderers, the lights and the sky of the
/// world.
/// </summary>
/// <remarks>
/// The lists are reused from frame to frame, as a <see cref="Threading.Mailbox{T}"/> reuses its values.
/// </remarks>
public sealed class WorldFrame
{
    private readonly List<(Entity Entity, Transform Transform, Camera Camera)> _cameras = [];

    private readonly List<(Transform Transform, PointLight Light)> _pointLights = [];

    private readonly List<(Transform Transform, SpotLight Light)> _spotLights = [];

    private readonly List<(Transform Transform, RectLight Light)> _rectLights = [];

    private readonly List<(Transform Transform, DirectionalLight Light)> _directionalLights = [];

    private readonly List<(PostProcessing Effects, Volume? Volume, Transform? Transform)> _postProcessings = [];

    private readonly List<(Ambiance Ambiance, Volume? Volume, Transform? Transform)> _ambiances = [];

    /// <summary>
    /// Each <see cref="Camera"/>, with its entity, which tells it from the other cameras from frame to frame.
    /// </summary>
    public ReadOnlySpan<(Entity Entity, Transform Transform, Camera Camera)> Cameras =>
        CollectionsMarshal.AsSpan(_cameras);

    public ReadOnlySpan<(Transform Transform, PointLight Light)> PointLights => CollectionsMarshal.AsSpan(_pointLights);

    public ReadOnlySpan<(Transform Transform, SpotLight Light)> SpotLights => CollectionsMarshal.AsSpan(_spotLights);

    public ReadOnlySpan<(Transform Transform, RectLight Light)> RectLights => CollectionsMarshal.AsSpan(_rectLights);

    public ReadOnlySpan<(Transform Transform, DirectionalLight Light)> DirectionalLights =>
        CollectionsMarshal.AsSpan(_directionalLights);

    /// <summary>
    /// Each <see cref="PostProcessing"/>, with the volume and the transform of its entity when it has them.
    /// </summary>
    public ReadOnlySpan<(PostProcessing Effects, Volume? Volume, Transform? Transform)> PostProcessings =>
        CollectionsMarshal.AsSpan(_postProcessings);

    /// <summary>
    /// Each <see cref="Ambiance"/>, with the volume and the transform of its entity when it has them.
    /// </summary>
    public ReadOnlySpan<(Ambiance Ambiance, Volume? Volume, Transform? Transform)> Ambiances =>
        CollectionsMarshal.AsSpan(_ambiances);

    public Sky? Sky { get; private set; }

    public float CoverOpacity { get; private set; }

    public ImmutableArray<Handle<Domain>> Domains { get; private set; } = [];

    /// <summary>
    /// Adds each component of type <typeparamref name="T"/> of <paramref name="ecs"/> to <paramref name="into"/>, with
    /// the transform of its entity.
    /// </summary>
    internal static void AddPlaced<T>(IEcs ecs, List<(Transform, T)> into)
        where T : unmanaged, IComponent
    {
        foreach (EcsChunk<Transform, T> chunk in ecs.Query<Transform, T>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                into.Add((chunk.First[i], chunk.Second[i]));
            }
        }
    }

    /// <summary>
    /// Adds each component of type <typeparamref name="T"/> of <paramref name="ecs"/> to <paramref name="into"/>,
    /// with the <see cref="Volume"/> and the transform of its entity when it has them.
    /// </summary>
    internal static void AddInVolumes<T>(IEcs ecs, List<(T, Volume?, Transform?)> into)
        where T : unmanaged, IComponent
    {
        foreach (EcsChunk<T> chunk in ecs.Query<T>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                into.Add(
                    (
                        chunk.First[i],
                        ecs.Has<Volume>(entity) ? ecs.Get<Volume>(entity) : null,
                        ecs.Has<Transform>(entity) ? ecs.Get<Transform>(entity) : null
                    )
                );
            }
        }
    }

    /// <summary>
    /// Fills the frame from the world, whole.
    /// </summary>
    internal void Fill(World world)
    {
        CoverOpacity = world.CoverOpacity;
        Domains = world.Domains;
        _cameras.Clear();
        _pointLights.Clear();
        _spotLights.Clear();
        _rectLights.Clear();
        _directionalLights.Clear();
        _postProcessings.Clear();
        _ambiances.Clear();
        Sky = null;
        foreach (EcsChunk<Transform, Camera> chunk in world.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                _cameras.Add((chunk.Entities[i], chunk.First[i], chunk.Second[i]));
            }
        }

        AddPlaced(world, _pointLights);
        AddPlaced(world, _spotLights);
        AddPlaced(world, _rectLights);
        AddPlaced(world, _directionalLights);
        AddInVolumes(world, _postProcessings);
        AddInVolumes(world, _ambiances);

        foreach (EcsChunk<Sky> chunk in world.Query<Sky>())
        {
            if (chunk.First.Length > 0)
                Sky = chunk.First[0];
        }
    }
}
