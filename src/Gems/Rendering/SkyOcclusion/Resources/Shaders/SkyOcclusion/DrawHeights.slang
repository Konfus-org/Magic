// The vertex stage of the view from above: the vertex of Bevy's crates/bevy_pbr/src/prepass/prepass.wesl, Bevy v0.20.1,
// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md), as the ShadowMaps gem's DrawShadowVertex draws the sun's
// cascades.
//
// Changes from the source:
// - The body is the forward renderer's DrawMeshVertex (ForwardRendering/Mesh.slang), which reads the vertex from the
//   scene's pool. Slang cannot call that entry from this one, so its lines are here again.
// - The pixel stage is the forward renderer's DrawDepthPixel or DrawMaskedDepthPixel.
// - The map of the solid surfaces (the pass header's y is 1) drops each porous instance: its vertices go outside the
//   view, so its triangles are clipped. Porous and solid instances share their batches.
// - What is higher than the top of the view is drawn at the top by the pipeline's depth clamp, as Bevy's
//   unclipped_depth does, not by its per-vertex emulation, which puts the inside of a large triangle below where it is.
module "SkyOcclusion/DrawHeights";
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Mesh;
import Core.Pass;

// The vertex is SV_VulkanVertexID, Vulkan's VertexIndex: the index plus the draw's vertex offset, which is the mesh's
// place in the scene's vertices. Slang's SV_VertexID subtracts the offset, as D3D's does.
[shader("vertex")]
public MeshVaryings DrawHeightVertex(uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    ForwardConstants constants = LoadForwardConstants();
    uint instance_index = GetInstanceIndex(constants, instance_id);
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[instance_index];
    Vertex vertex = scene.vertices[vertex_index];

    MeshVaryings out;
    if (GetPassHeader().y != 0u && (instance.flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u)
    {
        out = (MeshVaryings)0;
        out.position = float4(2.0, 2.0, 0.5, 1.0);
        return out;
    }

    float4x3 world_from_local = instance.world_from_local;
    out.world_position = mesh_position_local_to_world(world_from_local, float4(vertex.position, 1.0)).xyz;
    out.position = view.position_world_to_clip(out.world_position);
    out.uv = vertex.uv;
    out.world_normal = mesh_normal_local_to_world(vertex.normal, instance);
    out.world_tangent = mesh_tangent_local_to_world(world_from_local, vertex.tangent, instance.flags);
    out.previous_world_position = out.world_position;
    out.instance_index = instance_index;
    return out;
}
