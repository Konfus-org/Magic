using System.Numerics;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// A light of the environment that a gem makes for the reflections of smooth surfaces, filtered as
/// <see cref="EnvironmentLight"/> is. Where a surface is smooth, its specular light replaces the specular light of
/// <see cref="EnvironmentLight"/>, by a weight that goes from 1 at <paramref name="FadePerceptualRoughness"/> to 0 at
/// <paramref name="MaxPerceptualRoughness"/>.
/// </summary>
/// <remarks>
/// A surface follows its reflection through the distances, and takes the light of what the path meets. Where the path
/// goes behind what the light shows, the surface keeps the specular light of <see cref="EnvironmentLight"/>.
/// The light holds what covers the sky, so the sky occlusion does not dim it. The ambient occlusion's specular
/// occlusion does, as the light comes from one point and does not hold the contacts of each surface. Only the part that
/// the screen-space reflections leave reaches the surface: the alpha of
/// <see cref="SurfaceImages.EnvironmentVisibility"/>. A capture view does not read it, so the light does not reflect
/// itself.
/// </remarks>
/// <param name="Light">The filtered light, with no diffuse map.</param>
/// <param name="Distances">
/// The distances in metres from <paramref name="Centre"/> to what the light shows: six faces side by side, in the order
/// and with the texels of level 0 of the light without its border. The sky is at 65504 m, the most of a half float.
/// </param>
/// <param name="Centre">The point in the world that the light was drawn from.</param>
/// <param name="FadePerceptualRoughness">
/// The perceptual roughness at which the light starts to fade into the sky's.
/// </param>
/// <param name="MaxPerceptualRoughness">
/// The perceptual roughness from which the surface takes the sky's light alone.
/// </param>
public readonly record struct ReflectionLight(
    EnvironmentLight Light,
    GpuTexture Distances,
    Vector3 Centre,
    float FadePerceptualRoughness,
    float MaxPerceptualRoughness
);
