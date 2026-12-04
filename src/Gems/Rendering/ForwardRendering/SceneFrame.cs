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
    /// Each <see cref="PostProcessing"/>. One with no <see cref="Volume"/> holds everywhere, under every volume. A
    /// convex volume is not here while its model loads.
    /// </summary>
    public List<PostVolume> PostVolumes { get; } = [];

    public Sky? Sky { get; private set; }

    public float CoverOpacity { get; private set; }

    public ImmutableArray<Handle<Domain>> Domains { get; private set; } = [];

    public uint FrameIndex { get; private set; }

    /// <summary>
    /// Fills the frame from the world, whole. <paramref name="hulls"/> gives the shapes of the convex volumes.
    /// </summary>
    public void Fill(in Frame frame, Worlds.World world, ConvexHulls hulls)
    {
        FrameIndex = frame.Index;
        CoverOpacity = world.CoverOpacity;
        Domains = world.Domains;
        Cameras.Clear();
        PointLights.Clear();
        SpotLights.Clear();
        DirectionalLights.Clear();
        PostVolumes.Clear();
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

        foreach (EcsChunk<PostProcessing> chunk in world.Query<PostProcessing>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!world.Has<Volume>(entity))
                {
                    PostVolumes.Add(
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

                PostVolumes.Add(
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
internal readonly record struct PostVolume(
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
