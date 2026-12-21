// The world on the GPU: the vertices and indices of every mesh, the meshes, the instances that draw them and the
// rows of their materials. The instance is a port of Bevy's Mesh (crates/bevy_pbr/src/render/mesh_types.wesl) and its
// functions of crates/bevy_pbr/src/render/mesh_functions.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the vectors are rows, so a matrix of an instance is the transpose of Bevy's, and an
// instance names its mesh, its material and its batch, as Magic draws each instance with one indirect draw.
module "Magic/World/World";
import Magic.Core.Heap;

// A vertex as the shaders use it, unpacked from a GpuVertex (unpack_vertex).
public struct Vertex
{
    public float3 position;
    public float3 normal;
    public float4 tangent;
    public float2 uv;
    // The part of the sky that the rest of its mesh hides from the vertex (Vertex.Occlusion in Model.cs).
    public float occlusion;
}

// The twin of GpuVertex in GpuVertex.cs: a vertex as the vertex pool holds it, 24 bytes. The position is 3 16-bit
// counts of steps from the centre of the mesh's bounds, plus 32768 (PositionGrid.cs); the normal and the tangent are
// octahedral, 2 16-bit snorm values each, as meshoptimizer's meshopt_encodeFilterOct with 16 bits; the high half of
// position_z_flags is the sign of the tangent in bit 15 and the occlusion in the other 15 bits, unorm. A normal or a
// tangent of 0x80008000 is the zero vector.
public struct GpuVertex
{
    public uint position_xy;
    public uint position_z_flags;
    public uint normal;
    public uint tangent;
    public float2 uv;
}

// The twin of GpuMesh in GpuMesh.cs: one mesh's part of the index and vertex pools, and its bounds.
public struct GpuMesh
{
    public uint first_index;
    public uint index_count;
    public int vertex_offset;
    public uint vertex_count;
    // Bevy's Aabb: the centre and the half extents, in the mesh's own space.
    public float3 aabb_center;
    public float bounding_radius;
    public float3 aabb_half_extents;
    // The power of two of the step of the positions along x, y and z, plus 128, a byte each from the low byte up.
    public uint position_steps;
}

static const uint ZERO_OCTAHEDRAL = 0x80008000u;

// The vector of an octahedral pair of 16-bit snorm values: meshoptimizer's decodeFilterOct (vertexfilter.cpp, v1.3).
float3 unpack_octahedral(uint packed)
{
    if (packed == ZERO_OCTAHEDRAL)
        return float3(0.0);

    float2 e = float2(int(packed << 16u) >> 16, int(packed) >> 16) / 32767.0;
    float3 n = float3(e.x, e.y, 1.0 - abs(e.x) - abs(e.y));
    float t = max(-n.z, 0.0);
    n.x += n.x >= 0.0 ? -t : t;
    n.y += n.y >= 0.0 ? -t : t;
    return normalize(n);
}

// The vertex as the shaders use it, from its packed form and the bounds of its mesh.
public Vertex unpack_vertex(GpuVertex packed, GpuMesh mesh)
{
    Vertex vertex;
    float3 count = float3(
        float(packed.position_xy & 0xFFFFu),
        float(packed.position_xy >> 16u),
        float(packed.position_z_flags & 0xFFFFu)) - 32768.0;
    // Each step is a power of two, made from its bits: the product and the sum are exact, so two meshes give a grid
    // point that they share the same float (PositionGrid.cs).
    uint3 exponents = uint3(mesh.position_steps, mesh.position_steps >> 8u, mesh.position_steps >> 16u) & 0xFFu;
    float3 steps = asfloat((exponents - 1u) << 23u);
    vertex.position = mesh.aabb_center + count * steps;
    vertex.normal = unpack_octahedral(packed.normal);
    float sign = (packed.position_z_flags & 0x80000000u) != 0u ? -1.0 : 1.0;
    vertex.tangent = float4(unpack_octahedral(packed.tangent), sign);
    if (packed.tangent == ZERO_OCTAHEDRAL)
        vertex.tangent = float4(0.0);
    vertex.uv = packed.uv;
    vertex.occlusion = float((packed.position_z_flags >> 16u) & 0x7FFFu) / 32767.0;
    return vertex;
}

// The packed vertex with a new occlusion.
public GpuVertex with_occlusion(GpuVertex packed, float occlusion)
{
    GpuVertex result = packed;
    uint bits = uint(saturate(occlusion) * 32767.0 + 0.5);
    result.position_z_flags = (packed.position_z_flags & 0x8000FFFFu) | (bits << 16u);
    return result;
}

// The twin of GpuInstance in GpuInstance.cs.
public struct GpuInstance
{
    public float4x3 world_from_local;
    public float4x3 previous_world_from_local;
    // The inverse transpose of the 3x3 of world_from_local, which takes a normal to the world.
    public float3x3 local_from_world_transpose;
    public uint flags;
    public uint mesh;
    // The byte offset of the instance's material row in the materials buffer.
    public uint material;
    // The batch of draws that draws it: one material shader and one pipeline.
    public uint batch;
    // The row of the failure table that it shows, or 0 for none.
    public uint failure;
    // The first draw of its draw group, its batch and its mesh, whose instances draw together: a draw for each level of
    // detail of the mesh, from it on.
    public uint first_draw;
}

public static const uint MESH_FLAGS_SHADOW_CASTER_BIT = 1u << 26;
// Magic's own: the instance's material shader declares Porous = 1, so light goes through the gaps of its surface.
public static const uint MESH_FLAGS_POROUS_BIT = 1u << 27;
public static const uint MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT = 1u << 31;

// The twin of WorldConstants in WorldConstants.cs: the heap ids of the world's tables.
public struct WorldConstants
{
    public ArrayRef<GpuVertex> vertices;
    public ArrayRef<GpuMesh> meshes;
    public ArrayRef<GpuInstance> instances;
    public BufferRef materials;
    // The failure table (World/Failures.slang).
    public uint failures;
}

public float4 mesh_position_local_to_world(float4x3 world_from_local, float4 vertex_position)
{
    return float4(mul(vertex_position, world_from_local), 1.0);
}

public float3 mesh_normal_local_to_world(float3 vertex_normal, GpuInstance instance)
{
    if (any(vertex_normal != float3(0.0)))
        return normalize(mul(vertex_normal, instance.local_from_world_transpose));
    return vertex_normal;
}

public float4 mesh_tangent_local_to_world(float4x3 world_from_local, float4 vertex_tangent, uint mesh_flags)
{
    if (any(vertex_tangent != float4(0.0)))
    {
        float3x3 model = float3x3(world_from_local[0], world_from_local[1], world_from_local[2]);
        float sign_determinant = float((mesh_flags & MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT) != 0u) * 2.0 - 1.0;
        return float4(normalize(mul(vertex_tangent.xyz, model)), vertex_tangent.w * sign_determinant);
    }
    return vertex_tangent;
}

// The twin of GpuDraw in GpuDraw.cs: the mesh and the level of detail of one draw of the world.
public struct GpuDraw
{
    public uint mesh;
    // The level of detail of the mesh, from 0, the mesh's own indices.
    public uint level;
}

// The twin of GpuBatch in GpuBatch.cs: where a batch's draws go in each list, and its phase.
public struct GpuBatch
{
    // The batch's first key and its keys: a draw for each level of detail of the mesh of each of its draw groups.
    public uint first_draw;
    public uint max_draws;
    // The BATCH_PHASE_* of the batch.
    public uint phase;
    // Half the batch's first slot in each list: the culling gives each of its instances two slots.
    public uint first_slot;
}

// The twins of BatchPhase in BatchPhase.cs: where in the frame a batch draws.
public static const uint BATCH_PHASE_OPAQUE = 0u;
public static const uint BATCH_PHASE_MASKED = 1u;
public static const uint BATCH_PHASE_TRANSMISSIVE = 2u;
public static const uint BATCH_PHASE_TRANSPARENT = 3u;
