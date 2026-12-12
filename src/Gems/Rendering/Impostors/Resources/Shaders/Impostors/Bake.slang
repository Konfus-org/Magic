// The bake of a mesh's impostor atlases: each view of the octahedral grid, drawn orthographically into its tile of
// the atlases, as addons/octahedral_impostors/scripts/impostor_baker.gd of Godot-Octahedral-Impostors (wojtekpil and
// K. S. Ernest (iFire) Lee, MIT, THIRD-PARTY-NOTICES.md) draws them, with its normal_baker.material and the depth
// post process of its ImpostorBaker.tscn.
//
// Changes from the source:
// - The baker draws each view with Godot's renderer and copies the pictures into the atlases; here each view is one
//   draw straight into its tile, scissored to it, and the material shader gives the surface through EvaluateMaterial.
// - The base colour is the material's base colour. The baker's environment lights the scene with a white ambient light
//   alone, which gives the same colour.
// - The ORM atlas holds the material's occlusion, roughness and metallic, as the baker's pack_orm does with the
//   roughness and the metallic and no occlusion. Its alpha holds the material's diffuse transmission, so an impostor
//   lets the light through its leaves as its mesh does.
// - normal_baker.material writes Godot's NORMAL, in the view's space, as NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5.
//   Godot's view space has y up and z towards the camera; the view's basis here (GetFrameBasis) has y down. So the
//   normal is written in the view's own basis with the same encoding, and the draw decodes it in the same basis (see
//   THIRD-PARTY-NOTICES.md for why the source's decode is not kept).
// - The depth post process writes 1 - depth for an orthographic camera at the bounds' diagonal from the pivot, whose
//   far plane is twice that: 0.5 + the point's distance towards the camera over 4 times the radius here.
module "Impostors/Bake";
import Core.Heap;
import Core.Pass;
import Material.IMaterial;
import Surface.Surface;
import Scene.MaterialSurface;
import Scene.View;
import Scene.Scene;
import Shading.Mesh;
import Impostors.Octahedral;

// The twin of BakeConstants in Rows.cs.
public struct BakeConstants
{
    // The view row whose world_position is 0 and mip_bias 0, which EvaluateMaterial reads.
    public uint view;
    public uint scene;
    // The instance whose material the mesh bakes with.
    public uint instance;
    // The views along each side of the grid.
    public uint frames;
    public uint is_full_sphere;
    public uint pad0;
    public uint pad1;
    public uint pad2;
}

public struct BakeVaryings
{
    public float4 position : SV_Position;
    public float3 local_position : POSITION0;
    public float3 local_normal : NORMAL0;
    public float4 local_tangent : TANGENT0;
    public float2 uv : TEXCOORD0;
    public nointerpolation float3 frame_x : FRAMEX;
    public nointerpolation float3 frame_y : FRAMEY;
    public nointerpolation float3 frame_z : FRAMEZ;
    public float depth : DEPTH;
}

public struct BakeTargets
{
    public float4 albedo : SV_Target0;
    public float4 normal_depth : SV_Target1;
    public float4 orm : SV_Target2;
}

// The vertex of the mesh at the view in the pass header's y. The vertex id is the index alone: the draw adds the mesh's
// vertex offset here.
[shader("vertex")]
public BakeVaryings BakeImpostorVertex(uint vertex_index : SV_VulkanVertexID)
{
    BakeConstants constants = LoadConstants<BakeConstants>();
    SceneConstants scene = LoadConstants<SceneConstants>(constants.scene);
    GpuInstance instance = scene.instances[constants.instance];
    GpuMesh mesh = scene.meshes[instance.mesh];
    Vertex vertex = scene.vertices[uint(int(vertex_index) + mesh.vertex_offset)];
    bool is_full_sphere = constants.is_full_sphere != 0u;

    // impostor_baker.gd's state_camera_placement: the view of the grid point, at the bounds' diagonal from the pivot.
    uint frame = GetPassHeader().y;
    float frames = float(constants.frames);
    float2 grid = float2(float(frame % constants.frames), float(frame / constants.frames));
    float3 z = frame_xy_to_ray(grid, float2(frames - 1.0), is_full_sphere);
    float3 x;
    float3 y;
    get_frame_basis(z, x, y);

    // The camera's size is the bounds' diagonal, so a view's half side is the radius of the bounds' sphere.
    float radius = length(mesh.aabb_half_extents);
    float3 p = vertex.position - mesh.aabb_center;
    float2 uv = float2(dot(p, x), dot(p, y)) / radius * 0.5 + 0.5;
    float2 atlas_uv = (grid + uv) / frames;

    BakeVaryings out;
    // Magic's clip space has y up, and the atlas's rows go down.
    out.position = float4(atlas_uv.x * 2.0 - 1.0, 1.0 - atlas_uv.y * 2.0, 0.5 + dot(p, z) / (2.0 * radius), 1.0);
    out.local_position = vertex.position;
    out.local_normal = vertex.normal;
    out.local_tangent = vertex.tangent;
    out.uv = vertex.uv;
    out.frame_x = x;
    out.frame_y = y;
    out.frame_z = z;
    // The depth post process's 1 - depth, with the far plane at twice the diagonal from the camera.
    out.depth = 0.5 + dot(p, z) / (4.0 * radius);
    return out;
}

// The surface of the mesh at the fragment, written into the view's tile of the atlases.
[shader("pixel")]
public BakeTargets BakeImpostorPixel<TMaterial : IMaterial>(BakeVaryings in, bool is_front : SV_IsFrontFace)
{
    BakeConstants constants = LoadConstants<BakeConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view);
    SceneConstants scene = LoadConstants<SceneConstants>(constants.scene);
    GpuInstance instance = scene.instances[constants.instance];

    // The mesh as the material sees it: in its own space, which the view row places at the origin.
    MeshVaryings mesh;
    mesh.position = in.position;
    mesh.world_position = in.local_position;
    mesh.previous_world_position = in.local_position;
    mesh.world_normal = in.local_normal;
    mesh.world_tangent = in.local_tangent;
    mesh.uv = in.uv;
    mesh.instance_index = constants.instance;
    // The view's basis has y down and maps x to the atlas's right, which mirrors the mesh as Magic's cameras draw it:
    // its front faces wind the other way.
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, scene, instance, mesh, !is_front);

    // A masked material's holes stay empty, as Godot's alpha scissor leaves them.
    if (IsCutOut(surface))
        discard;

    // normal_baker.material: NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5, in the view's basis with y down.
    float3 n = float3(dot(surface.N, in.frame_x), dot(surface.N, in.frame_y), dot(surface.N, in.frame_z));
    float3 godot_view_normal = float3(n.x, -n.y, n.z);

    BakeTargets out;
    out.albedo = float4(surface.material.base_color.rgb, 1.0);
    out.normal_depth = float4(godot_view_normal * float3(-1.0, 1.0, -1.0) * 0.5 + 0.5, saturate(in.depth));
    out.orm = float4(surface.occlusion, surface.material.perceptual_roughness, surface.material.metallic,
        surface.material.diffuse_transmission);
    return out;
}
