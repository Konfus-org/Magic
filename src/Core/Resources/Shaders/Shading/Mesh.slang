// The vertex stage of the passes that draw the world's meshes: a port of the vertex of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl, with crates/bevy_pbr/src/render/mesh.wesl and forward_io.wesl, Bevy v0.20.1,
// MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The vertex is read from the world's pool by its index, as Magic has no vertex input.
// - The instance is the one in the slot of the culling's lists that the draw's instance id names.
// - There are no skins or morph targets.
module "Shading/Mesh";
import Core.Heap;
import Core.Pass;
import View.View;
import World.World;

// The twin of DrawConstants in DrawConstants.cs: what each draw of a view reads, at the heap id of the pass header's x.
// A gem that draws with more constants puts them after these, in the same buffer.
public struct DrawConstants
{
    public uint view;
    public uint world;
    // The slots of the view's lists of draws: the index of the instance that each instance id of a draw draws.
    public ArrayRef<uint> instance_slots;
}

public struct MeshVaryings
{
    public float4 position : SV_Position;
    public float3 world_position : POSITION0;
    public float3 previous_world_position : POSITION1;
    public float3 world_normal : NORMAL0;
    public float4 world_tangent : TANGENT0;
    public float2 uv : TEXCOORD0;
    public nointerpolation uint instance_index : INSTANCE0;
}

public DrawConstants LoadDrawConstants() { return LoadConstants<DrawConstants>(); }

public GpuView LoadView(DrawConstants constants) { return LoadConstants<GpuView>(constants.view); }

public WorldConstants LoadWorld(DrawConstants constants) { return LoadConstants<WorldConstants>(constants.world); }

// The index of the instance that a draw's instance id draws: the instance in that slot of the culling's lists.
public uint GetInstanceIndex(DrawConstants constants, uint instance_id)
{
    return constants.instance_slots[instance_id];
}

// The vertex is SV_VulkanVertexID, Vulkan's VertexIndex: the index plus the draw's vertex offset, which is the mesh's
// place in the world's vertices. Slang's SV_VertexID subtracts the offset, as D3D's does. The depth-only draws use
// this entry too.
[shader("vertex")]
public MeshVaryings DrawMeshVertex(uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    return GetMeshVaryings(vertex_index, instance_id);
}

// The body of DrawMeshVertex, for the vertex entries of other passes: Slang cannot call one entry from another.
public MeshVaryings GetMeshVaryings(uint vertex_index, uint instance_id)
{
    DrawConstants constants = LoadDrawConstants();
    uint instance_index = GetInstanceIndex(constants, instance_id);
    GpuView view = LoadView(constants);
    WorldConstants world = LoadWorld(constants);
    GpuInstance instance = world.instances[instance_index];
    Vertex vertex = world.vertices[vertex_index];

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
