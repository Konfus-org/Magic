// The vertex stage of the view from above: the forward renderer's DrawMeshVertex (ForwardRendering/Mesh.slang), as the
// ShadowMaps gem draws the sun's cascades with it.
//
// Changes from that entry:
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
    if (GetPassHeader().y != 0u)
    {
        ForwardConstants constants = LoadForwardConstants();
        GpuInstance instance = LoadScene(constants).instances[GetInstanceIndex(constants, instance_id)];
        if ((instance.flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u)
        {
            MeshVaryings out = (MeshVaryings)0;
            out.position = float4(2.0, 2.0, 0.5, 1.0);
            return out;
        }
    }

    return GetMeshVaryings(vertex_index, instance_id);
}
