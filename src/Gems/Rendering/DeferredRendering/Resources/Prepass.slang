// The depth, normal and motion prepass of the opaque meshes: a port of the fragment of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl and the material prepass of crates/bevy_pbr/src/render/pbr_prepass.wesl,
// Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the material evaluates the normal-mapped normal and the alpha for any material shader, and
// the normal, the motion and Bevy's deferred gbuffer are always written. The gbuffer is
// deferred_gbuffer_from_pbr_input's of crates/bevy_pbr/src/deferred/functions.wesl, unpacked into targets of floats:
// its first word (the base colour in sRGB and the perceptual roughness), its second (the emissive light, with the
// exposure applied) and its third (the reflectance, the metallic and the occlusion, and the diffuse transmission,
// which Bevy's does not hold), with no clearcoat. Its normal is the normal prepass's, and its one flag, porous, is
// that target's alpha. A failure flashes over the surface here, as the deferred lighting has no instance. Bevy's
// MAY_DISCARD shader def is an entry point of its own for a masked material, so that the prepass of an opaque one
// never discards for its material. Each draw leaves out the pixels of its fade (IsFadedOut), as the culling
// cross-fades an instance from one level of detail to the next.
module "DeferredRendering/Prepass";
import Magic.Material.IMaterial;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import Magic.Shading.Mesh;
import DeferredRendering.Shading;
import DeferredRendering.GBuffer;

[shader("pixel")]
public PrepassTargets DrawPrepassPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    return CreatePrepass<TMaterial>(in, is_front, false);
}

// The prepass of a masked material: Bevy's prepass with MAY_DISCARD.
[shader("pixel")]
public PrepassTargets DrawMaskedPrepassPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    return CreatePrepass<TMaterial>(in, is_front, true);
}

PrepassTargets CreatePrepass<TMaterial : IMaterial>(MeshVaryings in, bool is_front, bool may_discard)
{
    ShadingConstants constants = LoadShadingConstants();
    GpuView view = LoadView(constants.draw);
    WorldConstants world = LoadWorld(constants.draw);
    if (IsFadedOut(in.position.xy, in.fade))
        discard;

    GpuInstance instance = world.instances[in.instance_index];
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, world, instance, in, is_front);

    // Bevy's prepass_alpha_discard of a masked material.
    if (may_discard && IsCutOut(surface))
        discard;

    return CreatePrepassTargets(constants, view, world, instance, in, surface);
}
