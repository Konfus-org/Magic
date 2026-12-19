// The depth of a draw that writes no target but its depth: Bevy's shadow pass, ported from
// crates/bevy_pbr/src/prepass/prepass.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Both draws leave out the pixels that the instance's cross-fade between two levels of detail gives to its other
//   draw (IsFadedOut in Shading/Mesh.slang), with the pattern of frame 0, as a shadow map is not blended over frames.
module "DeferredRendering/Depth";
import Material.IMaterial;
import Surface.MaterialSurface;
import View.View;
import World.World;
import Shading.Mesh;
import DeferredRendering.Shading;

// The depth of an opaque draw: Bevy's shadow pass, which has no fragment of its own for an opaque material. It leaves
// out only the pixels of the draw's fade (IsFadedOut).
[shader("pixel")]
public void DrawDepthPixel(MeshVaryings in)
{
    if (IsFadedOut(in.position.xy, in.fade, 0u))
        discard;
}

// The depth of a masked draw: Bevy's prepass_alpha_discard, and the pixels of the draw's fade (IsFadedOut).
[shader("pixel")]
public void DrawMaskedDepthPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    if (IsFadedOut(in.position.xy, in.fade, 0u))
        discard;

    DrawConstants constants = LoadDrawConstants();
    GpuView view = LoadView(constants);
    WorldConstants world = LoadWorld(constants);
    GpuInstance instance = world.instances[in.instance_index];
    if (IsCutOut(EvaluateMaterial<TMaterial>(view, world, instance, in, is_front)))
        discard;
}
