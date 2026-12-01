// The settings of the screen-space reflections, through the constants of a gem that makes them. Without that gem, the
// forward shading adds the environment map's specular light itself.
//
// A port of ScreenSpaceReflectionsUniform of Bevy's crates/bevy_pbr/src/ssr/mod.rs and of the use_ssr test of
// apply_pbr_lighting in crates/bevy_pbr/src/render/pbr_functions.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT
// (THIRD-PARTY-NOTICES.md of the ScreenSpaceReflections gem): a surface whose roughness the reflections cover leaves
// the environment map's specular light to them, as they add it where their rays miss.
module "ForwardRendering/ScreenSpaceReflections";
import Core.Heap;
import Core.Pass;

// The heap id of the settings of the reflections; 0 when no gem makes them.
public struct ScreenSpaceReflectionsRef
{
    public uint id;
}

// Bevy's ScreenSpaceReflectionsUniform: the twin of ScreenSpaceReflectionsUniform in the ScreenSpaceReflections gem's
// Renderer.cs.
public struct ScreenSpaceReflectionsSettings
{
    public float min_perceptual_roughness;
    public float min_perceptual_roughness_fully_active;
    public float max_perceptual_roughness_starts_to_fade;
    public float max_perceptual_roughness;
    public float edge_fadeout_fully_active;
    public float edge_fadeout_no_longer_active;
    public float thickness;
    public uint linear_steps;
    public float linear_march_exponent;
    public uint bisection_steps;
    // A boolean converted to a `u32`.
    public uint use_secant;
}

// Bevy's use_ssr: whether the reflections add this surface's specular light from the environment map.
public bool uses_screen_space_reflections(ScreenSpaceReflectionsRef reflections, float perceptual_roughness)
{
    if (reflections.id == 0u)
        return false;

    ScreenSpaceReflectionsSettings ssr_settings = LoadConstants<ScreenSpaceReflectionsSettings>(reflections.id);
    return perceptual_roughness <= ssr_settings.max_perceptual_roughness
        && perceptual_roughness >= ssr_settings.min_perceptual_roughness;
}
