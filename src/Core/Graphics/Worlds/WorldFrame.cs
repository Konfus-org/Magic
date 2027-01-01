using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Worlds;

namespace Magic.Graphics.Worlds;

/// <summary>
/// What the game thread hands the render thread each frame: the cameras, the renderers, the lights, the sky and the
/// ambiances of the world.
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

    private readonly List<(Ambiance Ambiance, Volume Volume, Transform? Transform)> _ambiances = [];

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
    /// Each <see cref="Resources.Components.Ambiance"/> that has a <see cref="Volume"/>, with the volume and the transform of
    /// its entity when it has one.
    /// </summary>
    public ReadOnlySpan<(Ambiance Ambiance, Volume Volume, Transform? Transform)> Ambiances =>
        CollectionsMarshal.AsSpan(_ambiances);

    public Sky? Sky { get; private set; }

    /// <summary>
    /// The world's ambiance: the last <see cref="Resources.Components.Ambiance"/> with no <see cref="Volume"/>, or one with
    /// the defaults, which gives no light and no floor, when the world has none.
    /// </summary>
    public Ambiance Ambiance { get; private set; } = new();

    public float CoverOpacity { get; private set; }

    public ImmutableArray<AssetHandle<Domain>> Domains { get; private set; } = [];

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
    internal void Fill(World world, float coverOpacity)
    {
        CoverOpacity = coverOpacity;
        Domains = world.Domains;
        _cameras.Clear();
        _pointLights.Clear();
        _spotLights.Clear();
        _rectLights.Clear();
        _directionalLights.Clear();
        _postProcessings.Clear();
        _ambiances.Clear();
        Sky = null;
        Ambiance = new Ambiance();
        foreach (EcsChunk<Transform, Camera> chunk in world.Entities.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                _cameras.Add((chunk.Entities[i], chunk.First[i], chunk.Second[i]));
            }
        }

        AddPlaced(world.Entities, _pointLights);
        AddPlaced(world.Entities, _spotLights);
        AddPlaced(world.Entities, _rectLights);
        AddPlaced(world.Entities, _directionalLights);
        AddInVolumes(world.Entities, _postProcessings);

        foreach (EcsChunk<Ambiance> chunk in world.Entities.Query<Ambiance>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                AddAmbiance(world, chunk.Entities[i], chunk.First[i]);
            }
        }

        foreach (EcsChunk<Sky> chunk in world.Entities.Query<Sky>())
        {
            if (chunk.First.Length > 0)
                Sky = chunk.First[0];
        }
    }

    // The ambiance with no volume is the world's. Each other one holds in its volume, over it.
    private void AddAmbiance(World world, Entity entity, in Ambiance ambiance)
    {
        if (!world.Entities.Has<Volume>(entity))
        {
            Ambiance = ambiance;

            return;
        }

        _ambiances.Add(
            (
                ambiance,
                world.Entities.Get<Volume>(entity),
                world.Entities.Has<Transform>(entity) ? world.Entities.Get<Transform>(entity) : null
            )
        );
    }
}
