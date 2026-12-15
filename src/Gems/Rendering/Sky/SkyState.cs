using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;

namespace Magic.Sky;

/// <summary>
/// The light that lights the world, as a tool reads it: the direction towards it, its colour times its lux, and what
/// it is to the sky.
/// </summary>
public readonly record struct SunLight(Vector3 Towards, Vector3 Illuminance, DirectionalLightMode Mode);

/// <summary>
/// What the gem tells the console about the light of the world. Game thread.
/// </summary>
[Category("Sky")]
public sealed class SkyState : ISettings
{
    private readonly IEcs _ecs;

    internal SkyState(IEcs ecs) => _ecs = ecs;

    /// <summary>
    /// The directional light that lights the world, as Core's world step picks it. A tool that lights the same scene
    /// reads <c>query Sky.Sun</c>. With no directional light, it has no light and no direction.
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

            if (Graphics.Worlds.Sun.Pick(CollectionsMarshal.AsSpan(lights)) is not { } sun)
                return new SunLight(Vector3.Zero, Vector3.Zero, DirectionalLightMode.Default);

            return new SunLight(sun.DirectionToLight, sun.Illuminance, sun.Mode);
        }
    }

    /// <summary>
    /// What the sky's light is multiplied by: the <see cref="Ecs.Components.Sky.Brightness"/> of the world's sky, or 1
    /// with no sky.
    /// A tool reads <c>query Sky.Brightness</c>.
    /// </summary>
    public float Brightness
    {
        get
        {
            foreach (EcsChunk<Ecs.Components.Sky> chunk in _ecs.Query<Ecs.Components.Sky>())
            {
                if (chunk.First.Length > 0)
                    return chunk.First[0].Brightness;
            }

            return 1;
        }
    }
}
