// The depth of a draw that writes no target but its depth: Bevy's shadow pass, ported from
// crates/bevy_pbr/src/prepass/prepass.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
module "Shading/Depth";
import Core.Heap;
import Material.IMaterial;
import Scene.MaterialSurface;
import Scene.View;
import Scene.Scene;
import Shading.Mesh;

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
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    if (IsCutOut(EvaluateMaterial<TMaterial>(view, scene, instance, in, is_front)))
        discard;
}
