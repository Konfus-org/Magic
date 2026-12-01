// The draw of the impostor quads that the culling kept: a port of vertex(), blendedColor() and fragment() of
// addons/octahedral_impostors/materials/shaders/ImpostorShader.shader of Godot-Octahedral-Impostors (wojtekpil and
// K. S. Ernest (iFire) Lee, MIT, THIRD-PARTY-NOTICES.md), with its uniforms' defaults: alpha_clamp 0.5, depth_scale
// 0.05, scale the radius of the bounds' sphere and positionOffset the bounds' centre.
//
// Changes from the source:
// - One quad of six vertices for each instance, from the culling's slots, in place of a QuadMesh node for each.
// - The camera of a view of a light that is orthographic, as a cascade of the sun, has no position: the direction to
//   it is the view's backward direction.
// - The normal of each of the three views is decoded in that view's own basis, the one it was baked in, and the
//   three are blended in the mesh's space. The source blends the three encoded normals and decodes them as Godot's
//   NORMALMAP in the quad's TANGENT = cross(NORMAL, vec3(0,0,-1)) and BINORMAL = cross(TANGENT, NORMAL), which is not the
//   basis that the bake wrote them in (THIRD-PARTY-NOTICES.md).
// - The parallax's view direction is in the basis of the quad, from GetFrameBasis, in place of TANGENT, -BINORMAL and
//   NORMAL, for the same reason.
// - Godot's ALBEDO, NORMALMAP, ROUGHNESS and METALLIC become a MaterialSurface that the forward renderer's prepass and
//   lighting take, so an impostor is lit and shadowed as a mesh is. Godot's specular uniform is the renderer's
//   reflectance, 0.5.
// - The quad stands at the front of the bounds' sphere. Each pixel moves back from it, along the view, to the depth that
//   the atlas holds, and writes that depth as a conservative depth that is never nearer, as the
//   pixel depth offset of Ryan Brucks' octahedral impostors does ("Octahedral Impostors", shaderbits.com, 2018, which
//   the plugin's README names as its source). Its lighting and its shadow use that point. The plugin's quad stays
//   flat, so a quad in a map of the sun, turned to the sun through the pivot, shadows the half of the quad turned to
//   the camera that is behind the pivot.
module "Impostors/Draw";
import Core.Heap;
import Core.Pass;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Lights;
import ForwardRendering.Mesh;
import ForwardRendering.Prepass;
import ForwardRendering.Forward;
import ForwardRendering.ImpostorRow;
import Impostors.Octahedral;

// ImpostorShader.shader's uniforms.
static const float ALPHA_CLAMP = 0.5;
static const float DEPTH_SCALE = 0.05;

public struct ImpostorVaryings
{
    public float4 position : SV_Position;
    public float3 world_position : POSITION0;
    public float3 previous_world_position : POSITION1;
    // The point of the quad in the mesh's space.
    public float3 local_position : POSITION2;
    // The quad's UV, in [0, 1]^2.
    public float2 uv : TEXCOORD0;
    // The first view of the blend, and the weights of the three.
    public nointerpolation float2 grid_floor : GRID;
    public nointerpolation float4 weights : WEIGHTS;
    // The quad's basis in the mesh's space: right, down, and towards the camera.
    public nointerpolation float3 quad_x : QUADX;
    public nointerpolation float3 quad_y : QUADY;
    public nointerpolation float3 quad_z : QUADZ;
    // The direction to the camera of each pixel, in the mesh's space, for the parallax.
    public float3 local_to_camera : TOCAMERA;
    public nointerpolation uint instance_index : INSTANCE0;
}

GpuImpostor LoadImpostor(uint mesh)
{
    ArrayRef<GpuImpostor> table = { GetPassHeader().y };
    return table[mesh];
}

// The local position of a point of the world: the inverse of world_from_local, from the inverse transpose of its 3x3.
float3 to_local(GpuInstance instance, float3 world)
{
    float3 offset = world - instance.world_from_local[3];
    return mul(instance.local_from_world_transpose, offset);
}

float3 to_local_direction(GpuInstance instance, float3 world)
{
    return mul(instance.local_from_world_transpose, world);
}

// ImpostorShader.shader's vertex(): the quad of the instance, turned to the camera of the view, between the three
// views of the grid nearest it.
[shader("vertex")]
public ImpostorVaryings DrawImpostorVertex(uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    uint instance_index = GetInstanceIndex(constants, instance_id);
    GpuInstance instance = scene.instances[instance_index];
    GpuMesh mesh = scene.meshes[instance.mesh];
    GpuImpostor impostor = LoadImpostor(instance.mesh);
    bool is_full_sphere = false;

    float2 frames = float2(float(impostor.frames));
    float2 frames_minus_one = frames - 1.0;
    float3 pivot = mesh.aabb_center;

    // The direction from the pivot to the camera, in the mesh's space; an orthographic view looks along its z.
    float3 pivot_world = mul(float4(pivot, 1.0), instance.world_from_local).xyz;
    float3 to_camera_world = view.is_orthographic()
        ? -view.world_from_view[2].xyz
        : view.world_position - pivot_world;
    float3 pivot_to_camera_ray = normalize(to_local_direction(instance, to_camera_world));

    float2 grid = vector_to_grid(pivot_to_camera_ray, is_full_sphere);
    // bias and scale to 0 to 1
    grid = clamp((grid + 1.0) * 0.5, float2(0.0), float2(1.0));
    grid *= frames_minus_one;
    float2 grid_floor = min(floor(grid), frames_minus_one - 1.0);
    float4 weights = quad_blend_weights(grid - grid_floor);

    static const float2 corners[6] = { float2(0, 0), float2(1, 0), float2(1, 1), float2(0, 0), float2(1, 1), float2(0, 1) };
    float2 uv = corners[vertex_index % 6u];

    // radius * 2
    float radius = length(mesh.aabb_half_extents);
    float2 size = float2(2.0 * radius);
    float3 ray_a = frame_xy_to_ray(grid_floor, frames_minus_one, is_full_sphere);
    float3 ray_b = frame_xy_to_ray(get_second_frame(grid_floor, weights), frames_minus_one, is_full_sphere);
    float3 ray_c = frame_xy_to_ray(grid_floor + float2(1.0), frames_minus_one, is_full_sphere);
    float3 quad_ray = normalize(ray_a * weights.x + ray_b * weights.y + ray_c * weights.z);
    // The quad stands at the front of the bounds' sphere, so the depth that a pixel writes is never nearer than the
    // quad's, and the depth test still runs before the pixel stage.
    float3 local = sprite_projection(quad_ray, size, uv) + pivot + quad_ray * radius;

    ImpostorVaryings out;
    out.world_position = mul(float4(local, 1.0), instance.world_from_local).xyz;
    out.previous_world_position = mul(float4(local, 1.0), instance.previous_world_from_local).xyz;
    out.position = view.position_world_to_clip(out.world_position);
    out.local_position = local;
    out.uv = uv;
    out.grid_floor = grid_floor;
    out.weights = weights;
    get_frame_basis(quad_ray, out.quad_x, out.quad_y);
    out.quad_z = quad_ray;
    float3 to_camera = view.is_orthographic() ? to_camera_world : view.world_position - out.world_position;
    out.local_to_camera = to_local_direction(instance, to_camera);
    out.instance_index = instance_index;
    return out;
}

// The level of the atlases for a view's uv at the pixel, from how many of the view's texels the pixel covers, as
// NVIDIA's "Improved Batching via Texture Atlases" (Wloka, 2004) picks the level of an atlas by hand. The levels stop at
// 4 texels on a view's side (Mips.slang).
float get_level(GpuImpostor impostor, float2 uv)
{
    float2 texels = uv * impostor.frame_texels;
    float2 dx = ddx(texels);
    float2 dy = ddy(texels);
    float level = 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8));
    return clamp(level, 0.0, log2(impostor.frame_texels) - 2.0);
}

// blendedColor(): the atlas at uv in each of the three views, blended by their weights.
float4 blended_color(GpuImpostor impostor, TextureRef atlas, float2 uv, float2 grid_floor, float4 weights)
{
    return blended_color(impostor, atlas, uv, grid_floor, weights, get_level(impostor, uv));
}

float4 blended_color(GpuImpostor impostor, TextureRef atlas, float2 uv, float2 grid_floor, float4 weights, float level)
{
    float2 frames = float2(float(impostor.frames));
    float2 quad_size = float2(1.0) / frames;
    float2 uv_quad_a = quad_size * grid_floor + uv / frames;
    float2 uv_quad_b = uv_quad_a + quad_size * lerp(float2(0.0, 1.0), float2(1.0, 0.0), weights.w);
    float2 uv_quad_c = uv_quad_a + quad_size;

    float4 quad_a = atlas.SampleLevel(impostor.sampler, uv_quad_a, level);
    float4 quad_b = atlas.SampleLevel(impostor.sampler, uv_quad_b, level);
    float4 quad_c = atlas.SampleLevel(impostor.sampler, uv_quad_c, level);
    return quad_a * weights.x + quad_b * weights.y + quad_c * weights.z;
}

// The normal of one view's texel at uv, decoded in the view's own basis, in the mesh's space.
float3 view_normal(GpuImpostor impostor, float2 uv, float2 frame, float3 ray, float level)
{
    float2 frames = float2(float(impostor.frames));
    float4 encoded = impostor.normal_depth.SampleLevel(impostor.sampler, (frame + uv) / frames, level);
    // The bake's NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5, in Godot's view space with y up.
    float3 godot_view_normal = (encoded.xyz * 2.0 - 1.0) * float3(-1.0, 1.0, -1.0);
    float3 x;
    float3 y;
    get_frame_basis(ray, x, y);
    return godot_view_normal.x * x - godot_view_normal.y * y + godot_view_normal.z * ray;
}

// The point of the mesh that the atlas's depth at uv places along the quad's view, behind the quad at the front of the
// bounds' sphere: the bake's depth is 0.5 plus the point's distance towards the camera over 4 times the radius.
float3 depth_offset_position(ImpostorVaryings in, GpuMesh mesh, float depth)
{
    float radius = length(mesh.aabb_half_extents);
    return in.local_position + in.quad_z * min((depth - 0.5) * 4.0 * radius - radius, 0.0);
}

// The depth that a point of the mesh's space writes in the view.
float write_depth(GpuView view, GpuInstance instance, float3 local)
{
    float4 clip = view.position_world_to_clip(mul(float4(local, 1.0), instance.world_from_local).xyz);
    return clip.z / clip.w;
}

// fragment(): the surface of the impostor at the pixel, or a discard where the views see nothing. Also the mesh's
// varyings, as the forward renderer's prepass and lighting take them, at the point that the depth places, and that
// point in the mesh's space.
MaterialSurface impostor_surface(ImpostorVaryings in, GpuInstance instance, GpuMesh gpu_mesh, out MeshVaryings mesh, out float3 local)
{
    GpuImpostor impostor = LoadImpostor(instance.mesh);
    float2 frames_minus_one = float2(float(impostor.frames)) - 1.0;

    // The parallax of the depth, along the direction to the camera in the quad's basis.
    float3 to_camera = normalize(in.local_to_camera);
    float3 view_dir = normalize(float3(dot(to_camera, in.quad_x), dot(to_camera, in.quad_y), dot(to_camera, in.quad_z)));
    float2 base_uv = in.uv;
    // The level from the quad's own uv, whose derivatives the parallax does not break at the silhouette.
    float level = get_level(impostor, in.uv);
    float depth = blended_color(impostor, impostor.normal_depth, base_uv, in.grid_floor, in.weights, level).a;
    base_uv -= view_dir.xy / view_dir.z * (depth * DEPTH_SCALE);

    float4 base_tex = blended_color(impostor, impostor.albedo, base_uv, in.grid_floor, in.weights, level);
    float4 orm_tex = blended_color(impostor, impostor.orm, base_uv, in.grid_floor, in.weights, level);
    float surface_depth = blended_color(impostor, impostor.normal_depth, base_uv, in.grid_floor, in.weights, level).a;

    base_tex.a = clamp(pow(base_tex.a, ALPHA_CLAMP), 0.0, 1.0);
    if (base_tex.a - ALPHA_CLAMP < 0.0)
        discard;

    float3 local_normal =
        view_normal(impostor, base_uv, in.grid_floor, frame_xy_to_ray(in.grid_floor, frames_minus_one, false), level) * in.weights.x
        + view_normal(impostor, base_uv, get_second_frame(in.grid_floor, in.weights),
            frame_xy_to_ray(get_second_frame(in.grid_floor, in.weights), frames_minus_one, false), level) * in.weights.y
        + view_normal(impostor, base_uv, in.grid_floor + 1.0,
            frame_xy_to_ray(in.grid_floor + 1.0, frames_minus_one, false), level) * in.weights.z;
    float3 world_normal = normalize(mul(local_normal, instance.local_from_world_transpose));

    local = depth_offset_position(in, gpu_mesh, surface_depth);
    mesh.position = in.position;
    mesh.world_position = mul(float4(local, 1.0), instance.world_from_local).xyz;
    mesh.previous_world_position = mul(float4(local, 1.0), instance.previous_world_from_local).xyz;
    mesh.world_normal = world_normal;
    mesh.world_tangent = float4(normalize(mul(float4(in.quad_x, 0.0), instance.world_from_local).xyz), 1.0);
    mesh.uv = in.uv;
    mesh.instance_index = in.instance_index;

    MaterialSurface surface;
    surface.material = standard_material_new();
    surface.material.base_color = float4(base_tex.rgb, 1.0);
    surface.material.perceptual_roughness = orm_tex.g;
    surface.material.metallic = orm_tex.b;
    surface.N = world_normal;
    surface.occlusion = orm_tex.r;
    return surface;
}

public struct ImpostorPrepassTargets
{
    public float4 normal : SV_Target0;
    public float2 motion_vector : SV_Target1;
    public float4 deferred_base : SV_Target2;
    public float4 deferred_properties : SV_Target3;
    public float depth : SV_DepthLessEqual;
}

public struct ImpostorForwardTargets
{
    public float4 color : SV_Target0;
    public float depth : SV_DepthLessEqual;
}

[shader("pixel")]
public ImpostorPrepassTargets DrawImpostorPrepassPixel(ImpostorVaryings in)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    MeshVaryings mesh;
    float3 local;
    MaterialSurface surface = impostor_surface(in, instance, scene.meshes[instance.mesh], mesh, local);
    PrepassTargets prepass = WritePrepass(view, mesh, surface);

    ImpostorPrepassTargets out;
    out.normal = prepass.normal;
    out.motion_vector = prepass.motion_vector;
    out.deferred_base = prepass.deferred_base;
    out.deferred_properties = prepass.deferred_properties;
    out.depth = write_depth(view, instance, local);
    return out;
}

[shader("pixel")]
public ImpostorForwardTargets DrawImpostorForwardPixel(ImpostorVaryings in)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    Lights lights = LoadLights(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    MeshVaryings mesh;
    float3 local;
    MaterialSurface surface = impostor_surface(in, instance, scene.meshes[instance.mesh], mesh, local);

    ImpostorForwardTargets out;
    out.color = ShadeSurface(constants, view, scene, lights, instance, mesh, true, surface);
    out.depth = write_depth(view, instance, local);
    return out;
}

// The depth of an impostor in a shadow map: fragment()'s discard, and the depth that the atlas places.
[shader("pixel")]
public float DrawImpostorDepthPixel(ImpostorVaryings in) : SV_DepthLessEqual
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    GpuImpostor impostor = LoadImpostor(instance.mesh);
    float4 base_tex = blended_color(impostor, impostor.albedo, in.uv, in.grid_floor, in.weights);
    if (clamp(pow(base_tex.a, ALPHA_CLAMP), 0.0, 1.0) - ALPHA_CLAMP < 0.0)
        discard;

    float depth = blended_color(impostor, impostor.normal_depth, in.uv, in.grid_floor, in.weights).a;
    return write_depth(view, instance, depth_offset_position(in, scene.meshes[instance.mesh], depth));
}
