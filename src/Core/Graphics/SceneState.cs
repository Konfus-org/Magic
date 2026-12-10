using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;

namespace Magic.Graphics;

/// <summary>
/// The light that lights the world, as a tool reads it: the direction towards it, its colour times its lux, and what
/// it is to the sky.
/// </summary>
public readonly record struct SunLight(Vector3 Towards, Vector3 Illuminance, DirectionalLightMode Mode);

/// <summary>
/// What Core tells the console about the light of the world. Game thread.
/// </summary>
[Category("Scene")]
public sealed class SceneState : ISettings
{
    private readonly IEcs _ecs;

    internal SceneState(IEcs ecs) => _ecs = ecs;

    /// <summary>
    /// The directional light that lights the world, as the scene step picks it. A tool that lights the same scene reads
    /// <c>query Scene.Sun</c>. With no directional light, it has no light and no direction.
    /// </summary>
    public SunLight Sun
    {
        get
        {
            List<(Transform, DirectionalLight)> lights = [];
            SceneFrame.AddPlaced(_ecs, lights);

            if (Lights.PickSun(CollectionsMarshal.AsSpan(lights)) is not { } sun)
                return new SunLight(Vector3.Zero, Vector3.Zero, DirectionalLightMode.Default);

            return new SunLight(sun.DirectionToLight, sun.Illuminance, sun.Mode);
        }
    }

    /// <summary>
    /// What the sky's light is multiplied by: the <see cref="Sky.Brightness"/> of the world's sky, or 1 with no sky.
    /// A tool reads <c>query Scene.SkyBrightness</c>.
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
