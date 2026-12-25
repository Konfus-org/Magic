// The vertex stage of the passes that draw the world's meshes: a port of the vertex of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl, with crates/bevy_pbr/src/render/mesh.wesl and forward_io.wesl, Bevy
// v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The vertex is read from the world's pool by its index, as Magic has no vertex input.
// - The instance is the one in the slot of the culling's lists that the draw's instance id names. The slot also holds
//   the instance's fade, while the culling cross-fades it from one level of detail to the next (IsFadedOut).
// - There are no skins or morph targets.
//
// EncodeFade and IsFadedOut are a port of the dithered cross-fade of visibility ranges of Bevy v0.20.1:
// get_visibility_range_dither_level of crates/bevy_pbr/src/render/mesh_functions.wesl, and visibility_range_dither and
// DITHER_THRESHOLD_MAP of crates/bevy_pbr/src/render/pbr_functions.wesl, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
// Changes from the source:
// - The culling picks the two levels and the share of each (Culling/Cull.slang), where Bevy's vertex stage computes
//   the dither level from the camera's distance to the mesh and the mesh's visibility range.
// - The dither level is in the high 8 bits of the instance's slot, and its varying is the slot's high bits.
module "Magic/Shading/Mesh";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import Magic.World.World;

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
    // The part of the sky that the rest of its mesh hides from the point (Vertex.occlusion).
    public float occlusion : OCCLUSION0;
    public nointerpolation uint instance_index : INSTANCE0;
    // The fade of the draw's instance, in the high bits of a slot (IsFadedOut).
    public nointerpolation uint fade : FADE0;
}

// The bits of a slot that hold the index of an instance. The bits above them hold its fade.
public static const uint INSTANCE_INDEX_MASK = 0x00FFFFFFu;

// The fade of one of an instance's two draws while it crosses a switch, in the high 8 bits of its slot: Bevy's dither
// level (get_visibility_range_dither_level), from -16 to 16. The finer draw fades out, with a level of 0 to 16; the
// coarser draw fades in, with a level of -16 to 0. A level of 0 draws every pixel.
public uint EncodeFade(bool is_coarse, float coarse_share)
{
    int level = clamp(int(round(saturate(coarse_share) * 16.0)), 0, 16);
    if (is_coarse)
        level -= 16;
    return (uint(level) & 0xFFu) << 24u;
}

// Whether a draw leaves out the pixel at the window position pixel, by the dither level in the high bits of its slot:
// Bevy's visibility_range_dither. The two draws of an instance that crosses a switch take the complementary pixels of
// one 4x4 Bayer pattern (DITHER_THRESHOLD_MAP), which does not change from frame to frame.
public bool IsFadedOut(float2 pixel, uint fade)
{
    int level = int(fade) >> 24;
    if (level == 0)
        return false;
    if (level <= -16 || level >= 16)
        return true;

    static const uint4 DITHER_THRESHOLD_MAP = uint4(0x0a020800u, 0x060e040cu, 0x09010b03u, 0x050d070fu);
    uint2 coords = uint2(floor(pixel)) % 4u;
    int threshold = int((DITHER_THRESHOLD_MAP[coords.y] >> (coords.x * 8u)) & 0x0fu);
    return (level >= 0 && level + threshold >= 16) || (level < 0 && 1 + level + threshold <= 0);
}

public DrawConstants LoadDrawConstants() { return LoadConstants<DrawConstants>(); }

public GpuView LoadView(DrawConstants constants) { return LoadConstants<GpuView>(constants.view); }

public WorldConstants LoadWorld(DrawConstants constants) { return LoadConstants<WorldConstants>(constants.world); }

// The index of the instance that a draw's instance id draws: the instance in that slot of the culling's lists.
public uint GetInstanceIndex(DrawConstants constants, uint instance_id)
{
    return constants.instance_slots[instance_id] & INSTANCE_INDEX_MASK;
}

// The fade of the instance that a draw's instance id draws (IsFadedOut).
public uint GetInstanceFade(DrawConstants constants, uint instance_id)
{
    return constants.instance_slots[instance_id] & ~INSTANCE_INDEX_MASK;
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
    Vertex vertex = decode_vertex(world.vertices[vertex_index], world.meshes[instance.mesh]);

    MeshVaryings out;
    float4x3 world_from_local = instance.world_from_local;
    out.world_position = mesh_position_local_to_world(world_from_local, float4(vertex.position, 1.0)).xyz;
    out.position = view.position_world_to_clip(out.world_position);
    out.uv = vertex.uv;
    out.occlusion = vertex.occlusion;
    out.world_normal = mesh_normal_local_to_world(vertex.normal, instance);
    out.world_tangent = mesh_tangent_local_to_world(world_from_local, vertex.tangent, instance.flags);
    out.previous_world_position = mesh_position_local_to_world(
        instance.previous_world_from_local, float4(vertex.position, 1.0)).xyz;
    out.instance_index = instance_index;
    out.fade = GetInstanceFade(constants, instance_id);
    return out;
}
