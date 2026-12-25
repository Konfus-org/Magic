// The occlusion of each vertex of a porous mesh, such as a tree's crown. The mesh is drawn into an orthographic depth
// view from each of many directions over the whole sphere. Each vertex then counts the directions of its half sphere in
// which no other surface is in front of it.
//
// Source: a port of the ambient occlusion bake of BNAO, Felix Westin, https://github.com/Fewes/BNAO, commit
// bb5dc55fd7fe456dbbb87e82af08938eedb429ce, MIT (THIRD-PARTY-NOTICES.md): Assets/BNAO/Editor/BNAO.cs, and
// Assets/BNAO/Shaders/BNAO.shader and BNAO_PostProcess.shader.
//
// Changes from the source:
// - BNAO bakes into a texture over the mesh's UVs, one direction at a time. Here all the views are tiles of one depth
//   atlas, drawn in one pass, and one compute pass gives each vertex its value. The vertex keeps it in its occlusion,
//   as the material's surface reads it (EvaluateMaterialSurface in Surface/MaterialSurface.slang).
// - The views draw the mesh with the material of its first instance, so the holes of a masked material, such as the
//   gaps between needles, let the sky through. BNAO's alpha test does the same with the mesh's own shader.
// - BNAO's camera has the box's largest half extent as its half size and its distance from the centre. Here it is the
//   radius of the box's sphere, so that no corner of the box leaves a view.
// - BNAO moves the point along its normal by a fixed bias of 0.01. Here the bias is in texels of a view, so that it
//   holds for a mesh of any size.
// - BNAO keeps a running mean of the visibility over its samples, then divides it by its AO bias, 0.5 by default
//   (BNAO_PostProcess.shader). Here the mean is a sum over the directions, divided by the same bias. The occlusion is
//   1 minus that, so 0 sees all of its half sphere.
// - There are 256 directions, 16 by 16 tiles of the atlas, where BNAO's default is 1024. A vertex sees half of them.
// - Each view is 128 by 128 texels, so that a needle of a fir is about one texel wide. OcclusionBaker.cs holds both
//   values (Sides and ViewTexels).
module "Magic/Shading/Occlusion";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Material.IMaterial;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import Magic.Shading.Mesh;

// The twin of BakeOcclusionConstants in BakeOcclusionConstants.cs.
public struct BakeOcclusionConstants
{
    // The view row whose world_position is 0 and mip_bias 0, which EvaluateMaterialSurface reads.
    public uint view;
    public uint world;
    // The instance whose material the mesh is drawn with, and whose mesh gets the occlusion.
    public uint instance;
    // The views along each side of the atlas.
    public uint sides;
    // The texels along each side of a view.
    public uint view_texels;
    // The heap id of the depth atlas, which the compute pass reads.
    public uint depth;
}

// BNAO's default ShadowBias is 0.01 for its 2048 texel shadow map; here the point moves out by this many texels of a
// view. One texel is the size of a needle at the view's scale, so the point leaves its own card and no more.
static const float SHADOW_BIAS_TEXELS = 1.5;

// BNAO's default aoBias: the visibility over the whole sphere is divided by it. A point that sees all of its half
// sphere sees half the sphere, so it then has 1.
static const float AO_BIAS = 0.5;

// BNAO.cs's PointsOnSphere: direction k of n, spread evenly over the sphere along a golden spiral.
public float3 points_on_sphere(uint k, uint n)
{
    float inc = 3.14159265 * (3.0 - sqrt(5.0));
    float off = 2.0 / float(n);
    float y = float(k) * off - 1.0 + off / 2.0;
    float r = sqrt(1.0 - y * y);
    float phi = float(k) * inc;
    return float3(cos(phi) * r, y, sin(phi) * r);
}

public struct OcclusionVaryings
{
    public float4 position : SV_Position;
    public float3 local_position : POSITION0;
    public float3 local_normal : NORMAL0;
    public float4 local_tangent : TANGENT0;
    public float2 uv : TEXCOORD0;
}

// The point, from the centre of the mesh's box, in the view of direction dir: its place in the view, from 0 to 1, in
// xy, and its depth in z, more for a point nearer the camera.
float3 get_view_point(float3 point, float3 dir, float radius)
{
    FrameBasis basis = get_frame_basis(dir);
    float2 place = float2(dot(point, basis.x), dot(point, basis.y)) / radius * 0.5 + 0.5;
    return float3(place, 0.5 + dot(point, dir) / (2.0 * radius));
}

// The vertex of the mesh in the view of the direction in the pass header's y: BNAO's camera at the centre plus the
// direction times the radius, looking back at the centre. The vertex id is the index alone: the draw adds the mesh's
// vertex offset here.
[shader("vertex")]
public OcclusionVaryings BakeOcclusionVertex(uint vertex_index : SV_VulkanVertexID)
{
    BakeOcclusionConstants constants = LoadConstants<BakeOcclusionConstants>();
    WorldConstants world = LoadConstants<WorldConstants>(constants.world);
    GpuInstance instance = world.instances[constants.instance];
    GpuMesh mesh = world.meshes[instance.mesh];
    Vertex vertex = decode_vertex(world.vertices[uint(int(vertex_index) + mesh.vertex_offset)], mesh);

    uint direction = GetPassHeader().y;
    float3 dir = points_on_sphere(direction, constants.sides * constants.sides);
    float radius = max(length(mesh.aabb_half_extents), 1e-6);
    float3 view_point = get_view_point(vertex.position - mesh.aabb_center, dir, radius);
    float2 tile = float2(float(direction % constants.sides), float(direction / constants.sides));
    float2 atlas_uv = (tile + view_point.xy) / float(constants.sides);

    OcclusionVaryings out;
    // Magic's clip space has y up, and the atlas's rows go down.
    out.position = float4(uv_to_ndc(atlas_uv), view_point.z, 1.0);
    out.local_position = vertex.position;
    out.local_normal = vertex.normal;
    out.local_tangent = vertex.tangent;
    out.uv = vertex.uv;
    return out;
}

// The depth of an opaque material: all of its surface hides the sky.
[shader("pixel")]
public void BakeOcclusionPixel(OcclusionVaryings in)
{
}

// The depth of a masked material: its holes stay empty, as in its shadows.
[shader("pixel")]
public void BakeOcclusionMaskedPixel<TMaterial : IMaterial>(OcclusionVaryings in, bool is_front : SV_IsFrontFace)
{
    BakeOcclusionConstants constants = LoadConstants<BakeOcclusionConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view);
    WorldConstants world = LoadConstants<WorldConstants>(constants.world);
    GpuInstance instance = world.instances[constants.instance];

    // The mesh as the material sees it: in its own space, which the view row places at the origin.
    MeshVaryings mesh;
    mesh.position = in.position;
    mesh.world_position = in.local_position;
    mesh.previous_world_position = in.local_position;
    mesh.world_normal = in.local_normal;
    mesh.world_tangent = in.local_tangent;
    mesh.uv = in.uv;
    mesh.occlusion = 0.0;
    mesh.instance_index = constants.instance;
    mesh.fade = 0u;
    if (IsCutOut(EvaluateMaterialSurface<TMaterial>(view, world, instance, mesh, is_front)))
        discard;
}

// BNAO.shader's MODE_AO for each vertex of the mesh, own and extra, over all the directions at once: the share of the
// directions of the vertex's half sphere in which its view shows nothing in front of it.
[shader("compute")]
[numthreads(64, 1, 1)]
public void BakeVertexOcclusion(uint3 id : SV_DispatchThreadID)
{
    BakeOcclusionConstants constants = LoadConstants<BakeOcclusionConstants>();
    WorldConstants world = LoadConstants<WorldConstants>(constants.world);
    GpuInstance instance = world.instances[constants.instance];
    GpuMesh mesh = world.meshes[instance.mesh];
    if (id.x >= mesh.vertex_count)
        return;

    uint index = uint(mesh.vertex_offset) + id.x;
    GpuVertex packed = world.vertices[index];
    Vertex vertex = decode_vertex(packed, mesh);
    TextureRef depth = { constants.depth };
    float radius = max(length(mesh.aabb_half_extents), 1e-6);
    float bias = SHADOW_BIAS_TEXELS * 2.0 * radius / float(constants.view_texels);
    float3 from_center = vertex.position - mesh.aabb_center;
    // A vertex with no normal takes the way up, as EvaluateMaterialSurface does.
    float3 normal = NormalizeSafe(vertex.normal, float3(0.0, 1.0, 0.0));
    // BNAO's normal offset: the point moves out along its normal.
    float3 offset = from_center + normal * bias;

    uint count = constants.sides * constants.sides;
    float visible = 0.0;
    for (uint direction = 0u; direction < count; direction++)
    {
        float3 dir = points_on_sphere(direction, count);
        // BNAO's _ClampToHemisphere: a direction behind the normal sees nothing.
        if (dot(normal, dir) <= 0.0)
            continue;

        float3 view_point = get_view_point(offset, dir, radius);
        uint2 tile = uint2(direction % constants.sides, direction / constants.sides);
        uint2 texel = tile * constants.view_texels
            + uint2(clamp(view_point.xy * float(constants.view_texels), 0.0, float(constants.view_texels) - 1.0));
        // BNAO's shadow compare: lit when no surface is nearer the camera.
        if (view_point.z >= depth.Load(texel, 0u).r)
            visible += 1.0;
    }

    world.vertices[index] = create_vertex_with_occlusion(packed, 1.0 - saturate(visible / float(count) / AO_BIAS));
}
