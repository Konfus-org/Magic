using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;

namespace Magic.Graphics;

/// <summary>
/// What the game thread hands the render thread each frame: the cameras, the renderers, the lights and the sky of the
/// world.
/// </summary>
/// <remarks>
/// The lists are reused from frame to frame, as a <see cref="Threading.Mailbox{T}"/> reuses its values.
/// </remarks>
public sealed class SceneFrame
{
    private readonly List<(Transform Transform, Camera Camera)> _cameras = [];

    private readonly List<(Transform Transform, PointLight Light)> _pointLights = [];

    private readonly List<(Transform Transform, SpotLight Light)> _spotLights = [];

    private readonly List<(Transform Transform, DirectionalLight Light)> _directionalLights = [];

    private readonly List<PostVolume> _postVolumes = [];

    public ReadOnlySpan<(Transform Transform, Camera Camera)> Cameras => CollectionsMarshal.AsSpan(_cameras);

    public ReadOnlySpan<(Transform Transform, PointLight Light)> PointLights => CollectionsMarshal.AsSpan(_pointLights);

    public ReadOnlySpan<(Transform Transform, SpotLight Light)> SpotLights => CollectionsMarshal.AsSpan(_spotLights);

    public ReadOnlySpan<(Transform Transform, DirectionalLight Light)> DirectionalLights =>
        CollectionsMarshal.AsSpan(_directionalLights);

    /// <summary>
    /// Each <see cref="PostProcessing"/>. One with no <see cref="Volume"/> holds everywhere, under every volume. A
    /// convex volume is not here while its model loads.
    /// </summary>
    public ReadOnlySpan<PostVolume> PostVolumes => CollectionsMarshal.AsSpan(_postVolumes);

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
    /// Fills the frame from the world, whole. <paramref name="hulls"/> gives the shapes of the convex volumes.
    /// </summary>
    internal void Fill(Worlds.World world, ConvexHulls hulls)
    {
        CoverOpacity = world.CoverOpacity;
        Domains = world.Domains;
        _cameras.Clear();
        _pointLights.Clear();
        _spotLights.Clear();
        _directionalLights.Clear();
        _postVolumes.Clear();
        Sky = null;
        AddPlaced(world, _cameras);
        AddPlaced(world, _pointLights);
        AddPlaced(world, _spotLights);
        AddPlaced(world, _directionalLights);
        foreach (EcsChunk<PostProcessing> chunk in world.Query<PostProcessing>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!world.Has<Volume>(entity))
                {
                    _postVolumes.Add(
                        new PostVolume(
                            GpuVolume.Everywhere,
                            new Vector4(0, 0, 0, float.PositiveInfinity),
                            int.MinValue,
                            chunk.First[i],
                            [],
                            default,
                            default
                        )
                    );

                    continue;
                }

                // A volume with no place or no size holds nowhere, as Volume.GetWeight says.
                if (!world.Has<Transform>(entity))
                    continue;

                ref readonly Transform transform = ref world.Get<Transform>(entity);
                ref readonly Volume volume = ref world.Get<Volume>(entity);
                Vector3 size = Vector3.Abs(transform.Scale);
                if (MathF.Min(size.X, MathF.Min(size.Y, size.Z)) <= 0)
                    continue;

                float radius = size.Length() / 2;
                ImmutableArray<Vector4> planes = [];
                if (volume.Shape == VolumeShape.Convex)
                {
                    if (!hulls.TryGet(volume.Mesh, out ConvexHull? hull))
                        continue;

                    planes = hull.Planes;
                    radius = hull.Radius * MathF.Max(size.X, MathF.Max(size.Y, size.Z));
                }

                _postVolumes.Add(
                    new PostVolume(
                        GpuVolume.Create(transform, volume),
                        new Vector4(transform.Position, radius),
                        volume.Priority,
                        chunk.First[i],
                        planes,
                        transform,
                        volume
                    )
                );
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
/// One <see cref="PostProcessing"/> of the world: where its <see cref="Volume"/> is, the sphere around it, its
/// priority, its effects, for a convex volume the <see cref="ConvexHull.Planes"/> of its model, and the transform and
/// the volume of its entity. One with no volume has a sphere of no end.
/// </summary>
public readonly record struct PostVolume(
    GpuVolume Volume,
    Vector4 Sphere,
    int Priority,
    PostProcessing Effects,
    ImmutableArray<Vector4> Planes,
    Transform Transform,
    Volume Shape
)
{
    /// <summary>
    /// Gets how much of the effects holds at <paramref name="point"/> of the world, from 0 to 1.
    /// </summary>
    public float GetWeight(Vector3 point) =>
        float.IsPositiveInfinity(Sphere.W) ? 1 : Shape.GetWeight(Transform, point, Planes.AsSpan());
}

/// <summary>
/// One renderer of the world: its entity, where it is, and what it draws.
/// </summary>
internal readonly record struct RendererItem(Entity Entity, Matrix4x4 WorldFromLocal, Ecs.Components.Renderer Renderer);
