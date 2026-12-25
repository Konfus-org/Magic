// The bake of a mesh's impostor atlases: each view of the octahedral grid, drawn orthographically into its tile of
// the atlases, as addons/octahedral_impostors/scripts/impostor_baker.gd of Godot-Octahedral-Impostors (wojtekpil and
// K. S. Ernest (iFire) Lee, commit 6e3bb2c6, MIT, THIRD-PARTY-NOTICES.md) draws them, with its normal_baker.material
// and the depth post process of its ImpostorBaker.tscn.
//
// Changes from the source:
// - The baker draws each view with Godot's renderer and copies the pictures into the atlases; here each view is one
//   draw straight into its tile, scissored to it, and the material shader gives the surface through EvaluateMaterial.
// - The base colour is the material's base colour. The baker's environment lights the scene with a white ambient light
//   alone, which gives the same colour.
// - The albedo atlas holds its colours at gamma 2.2 (EncodeGamma), as the G-buffer keeps the albedo
//   (DeferredRendering/GBuffer.slang): an 8-bit channel then has about 4 times the steps for a dark colour. The source
//   stores the albedo linear.
// - The ORM atlas holds the material's occlusion and roughness in two channels; the baker's pack_orm holds the
//   roughness and the metallic and no occlusion. An impostor is not metallic, and its draw takes the diffuse
//   transmission from its material, which gives one value for the whole mesh, so an impostor lets the light through
//   its leaves as its mesh does.
// - normal_baker.material writes Godot's NORMAL, in the view's space, as NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5.
//   Godot's view space has y up and z towards the camera; the view's basis here (get_frame_basis) has y down. So the
//   normal is written in the view's own basis with the same encoding, and the draw decodes it in the same basis (see
//   THIRD-PARTY-NOTICES.md for why the source's decode is not kept).
// - The depth post process writes 1 - depth for an orthographic camera at the bounds' diagonal from the pivot, whose
//   far plane is twice that: 0.5 + the point's distance towards the camera over 4 times the radius here.
module "Impostors/Bake";
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Material.IMaterial;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import Magic.Shading.Mesh;
import DeferredRendering.Shading;
import Impostors.Octahedral;

// The twin of BakeImpostorConstants in BakeImpostorConstants.cs.
public struct BakeImpostorConstants
{
    // The view row whose world_position is 0 and mip_bias 0, which EvaluateMaterial reads.
    public uint view;
    public uint world;
    // The instance whose material the mesh bakes with.
    public uint instance;
    // The views along each side of the grid.
    public uint frames;
}

public struct BakeVaryings
{
    public float4 position : SV_Position;
    public float3 local_position : POSITION0;
    public float3 local_normal : NORMAL0;
    public float4 local_tangent : TANGENT0;
    public float2 uv : TEXCOORD0;
    public float occlusion : OCCLUSION0;
    public nointerpolation float3 frame_x : FRAMEX;
    public nointerpolation float3 frame_y : FRAMEY;
    public nointerpolation float3 frame_z : FRAMEZ;
    public float depth : DEPTH;
}

public struct BakeTargets
{
    public float4 albedo : SV_Target0;
    public float4 normal_depth : SV_Target1;
    public float2 orm : SV_Target2;
}

// The vertex of the mesh at the view in the pass header's y. The vertex id is the index alone: the draw adds the mesh's
// vertex offset here.
[shader("vertex")]
public BakeVaryings BakeImpostorVertex(uint vertex_index : SV_VulkanVertexID)
{
    BakeImpostorConstants constants = LoadConstants<BakeImpostorConstants>();
    WorldConstants world = LoadConstants<WorldConstants>(constants.world);
    GpuInstance instance = world.instances[constants.instance];
    GpuMesh mesh = world.meshes[instance.mesh];
    Vertex vertex = decode_vertex(world.vertices[uint(int(vertex_index) + mesh.vertex_offset)], mesh);

    // impostor_baker.gd's state_camera_placement: the view of the grid point, at the bounds' diagonal from the pivot.
    uint frame = GetPassHeader().y;
    float frames = float(constants.frames);
    float2 grid = float2(float(frame % constants.frames), float(frame / constants.frames));
    float3 z = frame_xy_to_ray(grid, float2(frames - 1.0));
    FrameBasis basis = get_frame_basis(z);

    // The camera's size is the bounds' diagonal, so a view's half side is the radius of the bounds' sphere.
    float radius = length(mesh.aabb_half_extents);
    float3 from_pivot = vertex.position - mesh.aabb_center;
    float2 uv = float2(dot(from_pivot, basis.x), dot(from_pivot, basis.y)) / radius * 0.5 + 0.5;
    float2 atlas_uv = (grid + uv) / frames;

    BakeVaryings out;
    // Magic's clip space has y up, and the atlas's rows go down.
    out.position =
        float4(atlas_uv.x * 2.0 - 1.0, 1.0 - atlas_uv.y * 2.0, 0.5 + dot(from_pivot, z) / (2.0 * radius), 1.0);
    out.local_position = vertex.position;
    out.local_normal = vertex.normal;
    out.occlusion = vertex.occlusion;
    out.local_tangent = vertex.tangent;
    out.uv = vertex.uv;
    out.frame_x = basis.x;
    out.frame_y = basis.y;
    out.frame_z = z;
    // The point's distance towards the camera over the radius, from 0 at the far side of the bounds' sphere to 1 at the
    // near side: all the 256 steps of the 8-bit channel. The source's depth post process spends a quarter of them.
    out.depth = 0.5 + dot(from_pivot, z) / (2.0 * radius);
    return out;
}

// The surface of the mesh at the fragment, written into the view's tile of the atlases.
[shader("pixel")]
public BakeTargets BakeImpostorPixel<TMaterial : IMaterial>(BakeVaryings in, bool is_front : SV_IsFrontFace)
{
    BakeImpostorConstants constants = LoadConstants<BakeImpostorConstants>();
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
    mesh.occlusion = in.occlusion;
    mesh.instance_index = constants.instance;
    mesh.fade = 0u;
    // The view's basis has y down and maps x to the atlas's right, which mirrors the mesh as Magic's cameras draw it:
    // its front faces wind the other way.
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, world, instance, mesh, !is_front);

    // A masked material's holes stay empty, as Godot's alpha scissor leaves them.
    if (IsCutOut(surface))
        discard;

    // normal_baker.material: NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5, in the view's basis with y down.
    float3 view_normal = float3(dot(surface.N, in.frame_x), dot(surface.N, in.frame_y), dot(surface.N, in.frame_z));
    float3 godot_view_normal = float3(view_normal.x, -view_normal.y, view_normal.z);

    BakeTargets out;
    // The albedo is stored at gamma 2.2, as the G-buffer keeps it, so that the 8 bits go to the dark colours.
    out.albedo = float4(EncodeGamma(surface.material.base_color.rgb), 1.0);
    out.normal_depth = float4(godot_view_normal * float3(-1.0, 1.0, -1.0) * 0.5 + 0.5, saturate(in.depth));
    out.orm = float2(surface.occlusion, surface.material.perceptual_roughness);
    return out;
}
