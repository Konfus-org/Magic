// The world on the GPU: the vertices and indices of every mesh, the meshes, the instances that draw them and the
// rows of their materials. The instance is a port of Bevy's Mesh (crates/bevy_pbr/src/render/mesh_types.wesl) and its
// functions of crates/bevy_pbr/src/render/mesh_functions.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the vectors are rows, so a matrix of an instance is the transpose of Bevy's, and an
// instance names its mesh, its material and its batch, as Magic draws each instance with one indirect draw.
module "ForwardRendering/Scene";
import Core.Heap;

// The twin of Magic.Assets.Vertex: 48 bytes.
public struct Vertex
{
    public float3 position;
    public float3 normal;
    public float4 tangent;
    public float2 uv;
}

// The twin of GpuMesh in Scene.cs: one mesh's part of the index and vertex pools, and its bounds.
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
    public uint pad;
}

// The twin of GpuInstance in Scene.cs.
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
    // Its draw group: its batch and its mesh, whose instances draw together.
    public uint group;
    public uint pad0;
    public uint pad1;
    public uint pad2;
}

// The alpha mode of the instance's material asset, in three bits from bit 21: the value of Bevy's
// STANDARD_MATERIAL_FLAGS_ALPHA_MODE_* shifted down to bit 0.
public static const uint MESH_FLAGS_ALPHA_MODE_SHIFT = 21u;
public static const uint MESH_FLAGS_ALPHA_MODE_BITS = 7u << 21;
// Magic's own: the prepass draws the instance, so the prepass depth at its pixels is its own.
public static const uint MESH_FLAGS_IN_PREPASS_BIT = 1u << 25;
public static const uint MESH_FLAGS_SHADOW_CASTER_BIT = 1u << 26;
// Magic's own: the instance's material shader declares Porous = 1, so the sky's occlusion fades through it.
public static const uint MESH_FLAGS_POROUS_TO_SKY_BIT = 1u << 27;
public static const uint MESH_FLAGS_NO_FRUSTUM_CULLING_BIT = 1u << 28;
public static const uint MESH_FLAGS_SHADOW_RECEIVER_BIT = 1u << 29;
public static const uint MESH_FLAGS_TRANSMITTED_SHADOW_RECEIVER_BIT = 1u << 30;
public static const uint MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT = 1u << 31;

// The twin of SceneConstants in Scene.cs: the heap ids of the scene's tables.
public struct SceneConstants
{
    public ArrayRef<Vertex> vertices;
    public ArrayRef<uint> indices;
    public ArrayRef<GpuMesh> meshes;
    public ArrayRef<GpuInstance> instances;
    public BufferRef materials;
    public uint instance_count;
    public uint mesh_count;
    public uint frame_count;
    // The failure table (ForwardRendering/Failures.slang).
    public uint failures;
    public uint pad0;
    public uint pad1;
    public uint pad2;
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

public float sign_determinant_model_3x3m(uint mesh_flags)
{
    return float((mesh_flags & MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT) != 0u) * 2.0 - 1.0;
}

public float4 mesh_tangent_local_to_world(float4x3 world_from_local, float4 vertex_tangent, uint mesh_flags)
{
    if (any(vertex_tangent != float4(0.0)))
    {
        float3x3 model = float3x3(world_from_local[0], world_from_local[1], world_from_local[2]);
        return float4(normalize(mul(vertex_tangent.xyz, model)), vertex_tangent.w * sign_determinant_model_3x3m(mesh_flags));
    }
    return vertex_tangent;
}
