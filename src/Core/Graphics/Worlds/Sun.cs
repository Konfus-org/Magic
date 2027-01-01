using System.Numerics;
using Magic.Resources.Components;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The directional light that lights the world.
/// </summary>
/// <param name="DirectionToLight">The unit direction from the world towards the light.</param>
/// <param name="Illuminance">Its color times its lux, as it reaches the world.</param>
/// <param name="AngularSize">Radians across its disc.</param>
/// <param name="Mode">Whether it is the sun, the moon or a light alone.</param>
public readonly record struct Sun(
    Vector3 DirectionToLight,
    Vector3 Illuminance,
    float AngularSize,
    DirectionalLightMode Mode
)
{
    // The sun's angular size as seen from the Earth, in radians. Source: SUN_ANGULAR_SIZE,
    // Bevy v0.20.1 (https://github.com/bevyengine/bevy).
    private const float SunAngularSize = 0.00930842f;

    /// <summary>
    /// The directional light that lights the world, as <see cref="DirectionalLight"/> picks it: the sun while it is
    /// less than 8 degrees under the horizon, else the moon while it is above, else the first light.
    /// </summary>
    public static Sun? Pick(ReadOnlySpan<(Transform Transform, DirectionalLight Light)> lights)
    {
        int sun = -1;
        int moon = -1;
        int first = -1;
        for (int i = 0; i < lights.Length; i++)
        {
            (Transform transform, DirectionalLight light) = lights[i];
            float elevation = -Vector3.Transform(Vector3.UnitZ, transform.Rotation).Y;
            if (light.Mode == DirectionalLightMode.Sun && sun < 0 && elevation > -MathF.Sin(8 * MathF.PI / 180))
                sun = i;
            else if (light.Mode == DirectionalLightMode.Moon && moon < 0 && elevation > 0)
                moon = i;
            else if (light.Mode == DirectionalLightMode.Default && first < 0)
                first = i;
        }

        int picked = first;
        if (sun >= 0)
            picked = sun;
        else if (moon >= 0)
            picked = moon;

        if (picked < 0)
            return null;

        (Transform pickedTransform, DirectionalLight pickedLight) = lights[picked];
        // The light shines along +Z, so the direction to it is -Z.
        Vector3 toLight = Vector3.Normalize(-Vector3.Transform(Vector3.UnitZ, pickedTransform.Rotation));
        Vector3 illuminance =
            new Vector3(pickedLight.Color.R, pickedLight.Color.G, pickedLight.Color.B) * pickedLight.Intensity;
        // Below the horizon, the light reaches the ground through no part of the sky.
        if (toLight.Y < 0)
            illuminance = Vector3.Zero;

        return new Sun(toLight, illuminance, SunAngularSize * pickedTransform.Scale.X, pickedLight.Mode);
    }

    /// <summary>
    /// The luminance of a linear color, by the weights of Rec. 709: ITU-R Recommendation BT.709-6 (2015), part 2.
    /// </summary>
    public static float GetLuminance(Vector3 color) => Vector3.Dot(color, new Vector3(0.2126f, 0.7152f, 0.0722f));

    /// <summary>
    /// The light that the brightest directional light gives the ground, in lux: its luminance on a level surface, 0 for
    /// a light under the horizon.
    /// </summary>
    /// <remarks>
    /// By day it is the sun's, and once the sun's falls under the moon's, the moon's.
    /// </remarks>
    internal static float GetGroundIlluminance(ReadOnlySpan<(Transform Transform, DirectionalLight Light)> lights)
    {
        float brightest = 0;
        foreach ((Transform transform, DirectionalLight light) in lights)
        {
            // The light shines along +Z, so the sine of its elevation is the Y of -Z.
            float elevation = -Vector3.Transform(Vector3.UnitZ, transform.Rotation).Y;
            float luminance = GetLuminance(new Vector3(light.Color.R, light.Color.G, light.Color.B));
            brightest = MathF.Max(brightest, luminance * light.Intensity * elevation);
        }

        return brightest;
    }
}
