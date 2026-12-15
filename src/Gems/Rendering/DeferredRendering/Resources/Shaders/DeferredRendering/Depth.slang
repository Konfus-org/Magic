// The depth of a draw that writes no target but its depth: Bevy's shadow pass, ported from
// crates/bevy_pbr/src/prepass/prepass.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
module "DeferredRendering/Depth";
import Material.IMaterial;
import View.View;
import World.World;
import Shading.Mesh;
import DeferredRendering.Shading;

// The depth of an opaque draw: Bevy's shadow pass, which has no fragment of its own for an opaque material. It does nothing, so the depth test runs early.
[shader("pixel")]
public void DrawDepthPixel(MeshVaryings in)
{
}

// The depth of a masked draw: Bevy's prepass_alpha_discard.
[shader("pixel")]
public void DrawMaskedDepthPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    DrawConstants constants = LoadDrawConstants();
    GpuView view = LoadView(constants);
    WorldConstants world = LoadWorld(constants);
    GpuInstance instance = world.instances[in.instance_index];
    if (IsCutOut(EvaluateMaterial<TMaterial>(view, world, instance, in, is_front)))
        discard;
}
