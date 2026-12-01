// The vertex stage of the shadow maps: the vertex of Bevy's crates/bevy_pbr/src/prepass/prepass.wesl, Bevy v0.20.1,
// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md), with UNCLIPPED_DEPTH_ORTHO and not its emulation.
//
// Changes from the source:
// - The body is the forward renderer's DrawMeshVertex (ForwardRendering/Mesh.slang), which reads the vertex from the
//   scene's pool. Slang cannot call that entry from this one, so its lines are here again.
// - The pixel stage is the forward renderer's DrawDepthPixel or DrawMaskedDepthPixel, which write no depth of their
//   own, so the unclipped depth is not written back as Bevy's fragment does.
// - What is nearer to the light than a cascade's near plane still casts through the pipeline's depth clamp
//   (PipelineDescriptions.DepthClamp, Vulkan's depthClampEnable), as Bevy's unclipped_depth does where the GPU has
//   it. Bevy emulates it only where the GPU has not (UNCLIPPED_DEPTH_ORTHO_EMULATION): that clamps each vertex, and
//   the depth between the vertices of a large triangle then runs from the clamped one, behind where the triangle is.
//   A roof slope of two triangles with its ridge in front of the near plane fell behind the logs under its eave, and
//   the sun lit them through it.
module "ShadowMaps/DrawShadows";
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Mesh;

// The vertex is SV_VulkanVertexID, Vulkan's VertexIndex: the index plus the draw's vertex offset, which is the mesh's
// place in the scene's vertices. Slang's SV_VertexID subtracts the offset, as D3D's does.
[shader("vertex")]
public MeshVaryings DrawShadowVertex(uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    ForwardConstants constants = LoadForwardConstants();
    uint instance_index = GetInstanceIndex(constants, instance_id);
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[instance_index];
    Vertex vertex = scene.vertices[vertex_index];

    MeshVaryings out;
    float4x3 world_from_local = instance.world_from_local;
    out.world_position = mesh_position_local_to_world(world_from_local, float4(vertex.position, 1.0)).xyz;
    out.position = view.position_world_to_clip(out.world_position);
    out.uv = vertex.uv;
    out.world_normal = mesh_normal_local_to_world(vertex.normal, instance);
    out.world_tangent = mesh_tangent_local_to_world(world_from_local, vertex.tangent, instance.flags);
    out.previous_world_position = mesh_position_local_to_world(instance.previous_world_from_local, float4(vertex.position, 1.0)).xyz;
    out.instance_index = instance_index;
    return out;
}
