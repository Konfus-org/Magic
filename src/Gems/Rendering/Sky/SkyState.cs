using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Resources.Components;

namespace Magic.Sky;

/// <summary>
/// The light that lights the world, as a tool reads it.
/// </summary>
/// <param name="DirectionToLight">The direction towards it.</param>
/// <param name="Illuminance">Its color times its lux.</param>
/// <param name="Mode">What it is to the sky.</param>
internal readonly record struct SunLight(Vector3 DirectionToLight, Vector3 Illuminance, DirectionalLightMode Mode);

/// <summary>
/// What the gem tells the CLI about the light of the world.
/// </summary>
/// <remarks>
/// Game thread.
/// </remarks>
internal sealed class SkyState
{
    private readonly IEcs _ecs;

    internal SkyState(IEcs ecs) => _ecs = ecs;

    /// <summary>
    /// The directional light that lights the world, as Core's world step picks it.
    /// </summary>
    /// <remarks>
    /// A tool that lights the same scene reads <c>query Rendering.Sky.Sun</c>. With no directional light, it has
    /// no light and no direction.
    /// </remarks>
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
    /// What the sky's light is multiplied by: the <see cref="Resources.Components.Sky.Brightness"/> of the world's sky, or 1
    /// with no sky.
    /// </summary>
    /// <remarks>
    /// A tool reads <c>query Rendering.Sky.Brightness</c>.
    /// </remarks>
    public float Brightness
    {
        get
        {
            foreach (EcsChunk<Resources.Components.Sky> chunk in _ecs.Query<Resources.Components.Sky>())
            {
                if (chunk.First.Length > 0)
                    return chunk.First[0].Brightness;
            }

            return 1;
        }
    }
}
