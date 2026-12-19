// The vertex stage of the passes that draw the world's meshes: a port of the vertex of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl, with crates/bevy_pbr/src/render/mesh.wesl and forward_io.wesl, Bevy v0.20.1,
// MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The vertex is read from the world's pool by its index, as Magic has no vertex input.
// - The instance is the one in the slot of the culling's lists that the draw's instance id names. The slot also holds
//   the instance's fade, while the culling cross-fades it from one level of detail to the next (IsFadedOut).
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
    // The part of the sky that the rest of its mesh hides from the point (Vertex.occlusion).
    public float occlusion : OCCLUSION0;
    public nointerpolation uint instance_index : INSTANCE0;
    // The fade of the draw's instance, in the high bits of a slot (IsFadedOut).
    public nointerpolation uint fade : FADE0;
}

// The bits of a slot that hold the index of an instance. The bits above them hold its fade.
public static const uint INSTANCE_INDEX_MASK = 0x00FFFFFFu;

// The slot bit of the coarser of an instance's two draws while it crosses a switch of its level of detail.
public static const uint FADE_COARSE_BIT = 0x80000000u;

// The fade of one of an instance's two draws while it crosses a switch, in the high bits of its slot: whether it is
// the coarser draw, and the share of the pixels that the coarser draw takes, in 7 bits. A slot with no fade draws
// every pixel.
public uint EncodeFade(bool is_coarse, float coarse_share)
{
    return (is_coarse ? FADE_COARSE_BIT : 0u) | (uint(round(saturate(coarse_share) * 127.0)) << 24u);
}

// Whether a draw leaves out the pixel at the window position pixel, by the fade in the high bits of its slot. The two
// draws of an instance that crosses a switch take the complementary pixels of one 4x4 Bayer pattern: the coarser draw
// takes those whose threshold is under its share, the finer draw the others. In a camera's view, the thresholds turn
// by the golden ratio each frame, so that TAA blends the two draws into a mix, as Unreal Engine's dithered LOD
// transition. A shadow map takes frame 0: its filter blends the pattern, and a pattern that changed each frame would
// make the shadow flicker.
public bool IsFadedOut(float2 pixel, uint fade, uint frame)
{
    if (fade == 0u)
        return false;

    static const uint bayer[16] = { 0u, 8u, 2u, 10u, 12u, 4u, 14u, 6u, 3u, 11u, 1u, 9u, 15u, 7u, 13u, 5u };
    uint2 at = uint2(pixel) & 3u;
    float threshold = frac((float(bayer[at.y * 4u + at.x]) + 0.5) / 16.0 + float(frame % 64u) * 0.618034);
    float coarse_share = float((fade >> 24u) & 0x7Fu) / 127.0;
    bool is_coarse_pixel = threshold < coarse_share;
    return is_coarse_pixel != ((fade & FADE_COARSE_BIT) != 0u);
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

// The weight of the normal of the crown's ellipsoid against a leaf's own normal (GetCrownNormal).
static const float CROWN_NORMAL_WEIGHT = 1.5;

// The normal that a vertex lights with, in the mesh's space. A porous mesh, such as the needles of a tree, is a crown
// of many small leaves, which lights as one shape: its normal bends out of the ellipsoid in the mesh's box, so the
// crown has a lit side and a shaded side. The ellipsoid's normal follows the crown's shape: the sides of a tall, thin
// fir face out. A bend out from the box's centre turned the top half of a fir up and the bottom half down. The leaves'
// own normals turn with each leaf, and each level of detail and the impostor keep other leaves, so a crown lit by them
// alone changed its light at each switch. The bent normal is the same at each level and in the impostor's bake.
public float3 GetCrownNormal(GpuMesh mesh, uint flags, float3 position, float3 normal)
{
    float3 out_of_crown = position - mesh.aabb_center;
    if ((flags & MESH_FLAGS_POROUS_BIT) == 0u || dot(out_of_crown, out_of_crown) == 0.0)
        return normal;

    float3 squared_extents = max(mesh.aabb_half_extents * mesh.aabb_half_extents, 1e-8);
    return normalize(normalize(normal) + CROWN_NORMAL_WEIGHT * normalize(out_of_crown / squared_extents));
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
    out.occlusion = vertex.occlusion;
    GpuMesh mesh = world.meshes[instance.mesh];
    float3 normal = GetCrownNormal(mesh, instance.flags, vertex.position, vertex.normal);
    out.world_normal = mesh_normal_local_to_world(normal, instance);
    out.world_tangent = mesh_tangent_local_to_world(world_from_local, vertex.tangent, instance.flags);
    out.previous_world_position = mesh_position_local_to_world(instance.previous_world_from_local, float4(vertex.position, 1.0)).xyz;
    out.instance_index = instance_index;
    out.fade = GetInstanceFade(constants, instance_id);
    return out;
}
