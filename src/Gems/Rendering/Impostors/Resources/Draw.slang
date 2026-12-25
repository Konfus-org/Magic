// The draw of the impostor quads that the culling kept: a port of vertex(), blendedColor() and fragment() of
// addons/octahedral_impostors/materials/shaders/ImpostorShader.shader of Godot-Octahedral-Impostors (wojtekpil and K.
// S. Ernest (iFire) Lee, commit 6e3bb2c6, MIT, THIRD-PARTY-NOTICES.md), with its uniforms' defaults: alpha_clamp 0.5,
// scale the radius of the bounds' sphere and positionOffset the bounds' centre.
//
// Changes from the source:
// - Each impostor shows one view of the grid (get_shown_view), in place of the blend of the three views nearest the
//   camera: the camera's move switched a pixel between views, and a strafe made each far tree snap. The quad turns to
//   the camera, and the view's normals and depths turn with it, as a billboard's do. A pixel reads each atlas once.
// - fragment()'s parallax, a shift of the uv by the depth times depth_scale 0.05, is left out: it read six more texels
//   for a shift of a few texels.
// - fragment() cuts out where pow(alpha, alpha_clamp) is under alpha_clamp: a coverage under 0.25. Here the cut is at
//   a coverage of alpha_clamp, as a masked material's alpha cutoff of 0.5 cuts its filtered alpha. The atlases hold
//   values weighted by coverage, so a texel that a branch covers a quarter of shows the branch at full colour: kept
//   at 0.25, the thin branches of a crown grow into brown spots.
// - One quad of six vertices for each instance, from the culling's slots, in place of a QuadMesh node for each.
// - The quad covers only the mesh's box as its view sees it, and the texels that the levels spread past the box, not
//   the whole square of the bounds' sphere. Its uv is the part of the view that it covers. Each pixel of the square
//   cost a pixel stage, also where it cut out.
// - The camera of an orthographic view, such as a view of a directional light, has no position: the direction to it
//   is the view's backward direction.
// - The normal of the shown view is decoded in the quad's basis (get_frame_basis), in the mesh's space: the basis that
//   the bake wrote it in, turned with the quad. The source blends the three encoded normals and decodes them as Godot's
//   NORMALMAP in the quad's TANGENT = cross(NORMAL, vec3(0,0,-1)) and BINORMAL = cross(TANGENT, NORMAL), which is not
//   the basis that the bake wrote them in (THIRD-PARTY-NOTICES.md).
// - Godot's ALBEDO, NORMALMAP and ROUGHNESS become a MaterialSurface that the renderer's prepass and lighting take, so
//   an impostor is lit and shadowed as a mesh is. It is not metallic, and its diffuse transmission is its material's.
//   Godot's specular uniform is the renderer's reflectance, 0.5.
// - The quad stands at the front of the bounds' sphere, with each corner moved there along the camera's ray, so that it
//   covers the pixels of the plugin's quad through the pivot. Each pixel moves back from it, along the view, to the
//   depth that the atlas holds, and writes that depth as a conservative depth that is never nearer, as the pixel depth
//   offset of Ryan Brucks' octahedral impostors does ("Octahedral Impostors", shaderbits.com, 2018, which the plugin's
//   README names as its source). Its lighting and its shadow use that point. The plugin's quad stays flat, so a quad
//   in a view of a directional light, turned to the light through the pivot, shadows the half of the quad turned to
//   the camera that is behind the pivot.
// - A pixel that the instance's cross-fade with its mesh gives to the mesh is left out (IsFadedOut in
//   Shading/Mesh.slang).
module "Impostors/Draw";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Impostors.Octahedral;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import Magic.Shading.Mesh;
import DeferredRendering.Shading;
import DeferredRendering.GBuffer;

// The impostor row of a mesh: the twin of GpuImpostor in GpuImpostor.cs. A mesh whose frame_texels is 0 has no
// impostor.
public struct GpuImpostor
{
    // The colour of each view, with its coverage in a.
    public TextureRef albedo;
    // The normal of each view in its own frame, in x and y: its z is the rest of the length (decode_view_normal).
    public TextureRef normal;
    // The occlusion and the roughness of each view.
    public TextureRef orm;
    public SamplerRef sampler;
    // The views along each side of the grid.
    public uint frames;
    // The texels along each side of a view; 0 for no impostor yet.
    public float frame_texels;
    // The depth of each view in r.
    public TextureRef depth;
    public uint pad1;
}

// ImpostorShader.shader's alpha_clamp: the least coverage that the draw keeps.
static const float ALPHA_CLAMP = 0.5;

public struct ImpostorVaryings
{
    public float4 position : SV_Position;
    // The point of the quad in the mesh's space.
    public float3 local_position : POSITION0;
    // The quad's UV, in [0, 1]^2.
    public float2 uv : TEXCOORD0;
    // The view of the grid that each pixel reads.
    public nointerpolation float2 grid : GRID;
    // The quad's right and its direction towards the camera, in the mesh's space.
    public nointerpolation float3 quad_x : QUADX;
    public nointerpolation float3 quad_z : QUADZ;
    public nointerpolation uint instance_index : INSTANCE0;
    // The fade of the draw while its instance crosses to its impostor (IsFadedOut).
    public nointerpolation uint fade : FADE0;
}

GpuImpostor LoadImpostor(uint mesh)
{
    ArrayRef<GpuImpostor> table = { GetPassHeader().y };
    return table[mesh];
}

float3 to_local_direction(GpuInstance instance, float3 world)
{
    return mul(instance.local_from_world_transpose, world);
}

// The half extents of the mesh's box in a view from direction ray, along the view's x and y (get_frame_basis). The
// pivot is the box's centre, so the box covers the same distance on each side of it.
float2 get_box_half_extents(float3 ray, GpuMesh mesh)
{
    FrameBasis basis = get_frame_basis(ray);
    return float2(dot(abs(basis.x), mesh.aabb_half_extents), dot(abs(basis.y), mesh.aabb_half_extents));
}

// The coarsest level of the atlases that the draw reads: the levels stop at 4 texels on a view's side (Mips.slang).
float get_max_level(GpuImpostor impostor)
{
    return log2(impostor.frame_texels) - 2.0;
}

// The view of the grid that an impostor shows. A camera's view shows one view: the view next to the horizon along the
// mesh's +z, on its upper side, so that it shows the tree as a camera a little above its foot does, and a move of the
// camera never switches it. A forest's trees stand at random turns, so they still show different sides. A view of a
// directional light shows the view nearest the light, so that the depths in the map are the ones that the tree has
// from the light, and the tree shadows itself as the mesh does. The light does not move with the camera.
float2 get_shown_view(float3 pivot_to_camera_ray, bool is_light_view, float2 frames_minus_one)
{
    float3 ray = is_light_view ? pivot_to_camera_ray : float3(0.0, 0.0, 1.0);
    float2 grid = (vec_to_sphere_oct(ray) + 1.0) * 0.5 * frames_minus_one;
    return is_light_view ? round(grid) : min(floor(grid), frames_minus_one - 1.0);
}

// ImpostorShader.shader's vertex(): the quad of the instance, turned to the camera of the view, with the one view that
// the impostor shows.
[shader("vertex")]
public ImpostorVaryings DrawImpostorVertex(
    uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    ShadingConstants constants = LoadShadingConstants();
    GpuView view = LoadView(constants.draw);
    WorldConstants world = LoadWorld(constants.draw);
    uint instance_index = GetInstanceIndex(constants.draw, instance_id);
    GpuInstance instance = world.instances[instance_index];
    GpuMesh mesh = world.meshes[instance.mesh];
    GpuImpostor impostor = LoadImpostor(instance.mesh);

    float2 frames = float2(float(impostor.frames));
    float2 frames_minus_one = frames - 1.0;
    float3 pivot = mesh.aabb_center;

    // The direction from the pivot to the camera, in the mesh's space; an orthographic view looks along its z.
    float3 pivot_world = mul(float4(pivot, 1.0), instance.world_from_local).xyz;
    float3 to_camera_world = view.is_orthographic()
        ? -view.world_from_view[2].xyz
        : view.world_position - pivot_world;
    float3 to_camera = to_local_direction(instance, to_camera_world);
    float3 pivot_to_camera_ray = normalize(to_camera);

    float2 grid = get_shown_view(pivot_to_camera_ray, view.is_light_view != 0u, frames_minus_one);

    static const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(1, 1), float2(0, 0), float2(1, 1), float2(0, 1)
    };

    // radius * 2
    float radius = length(mesh.aabb_half_extents);
    float2 size = float2(2.0 * radius);

    // The part of the view that the mesh's box covers, from the centre of the view, and the texels that the levels
    // spread past it. The bake covers a texel of level 0 when its centre is in the mesh, so in the box. Each level
    // averages the level above it, and the filter mixes the texels within one texel of a point. So a coverage that the
    // draw keeps (ALPHA_CLAMP) reaches at most half a texel of the level that a pixel reads past the box. get_level
    // reads at most get_max_level, so the quad grows by half a texel of that level on each side, and not past the view.
    float2 box = get_box_half_extents(frame_xy_to_ray(grid, frames_minus_one), mesh) / radius;
    box = min(box + exp2(get_max_level(impostor)) / impostor.frame_texels, float2(1.0));
    float2 uv = 0.5 + (corners[vertex_index % 6u] - 0.5) * box;
    // The quad stands at the front of the bounds' sphere, so the depth that a pixel writes is never nearer than the
    // quad's, and the depth test still runs before the pixel stage. A corner moves there along the camera's ray through
    // its place on the plane of the pivot, so the quad covers the pixels of the plugin's quad: moved along its own
    // normal at the size of the sphere, it was distance / (distance - radius) larger than the mesh.
    // The culling never gives the proxy to a view whose eye is in the sphere (the eye is at distance 0, so it picks the
    // finest level), so the factor is above 0.
    float3 corner = sprite_projection(pivot_to_camera_ray, size, uv) + pivot;
    float3 local = corner + pivot_to_camera_ray * radius;
    if (!view.is_orthographic())
    {
        float3 camera = pivot + to_camera;
        local = camera + (corner - camera) * (1.0 - radius / length(camera - pivot));
    }

    float3 world_position = mul(float4(local, 1.0), instance.world_from_local).xyz;

    ImpostorVaryings out;
    out.position = view.position_world_to_clip(world_position);
    out.local_position = local;
    out.uv = uv;
    out.grid = grid;
    out.quad_x = get_frame_basis(pivot_to_camera_ray).x;
    out.quad_z = pivot_to_camera_ray;
    out.instance_index = instance_index;
    out.fade = GetInstanceFade(constants.draw, instance_id);
    return out;
}

// The level of the atlases for a view's uv at the pixel: the level of detail of the Vulkan specification ("Scale Factor
// and Level-of-Detail", lambda = log2 of the larger of the lengths of the uv's derivatives in texels), with the texels
// of one view, not of the whole atlas, so that a level stops at the view's border (NVIDIA, "Improve Batching Using
// Texture Atlases", WP-01387-001-v01).
float get_level(GpuImpostor impostor, float2 uv)
{
    float2 texels = uv * impostor.frame_texels;
    float2 dx = ddx(texels);
    float2 dy = ddy(texels);
    float level = 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8));
    return clamp(level, 0.0, get_max_level(impostor));
}

// The view of the grid that a pixel reads: the impostor's one view, turned with the quad.
struct PickedView
{
    // The pixel's uv in the atlases.
    float2 uv;
    // The direction from the mesh to the view's camera, in the mesh's space: the quad's, so that the view's normals and
    // depths turn with the quad.
    float3 ray;
}

PickedView get_picked_view(GpuImpostor impostor, ImpostorVaryings in)
{
    float2 frames = float2(float(impostor.frames));
    PickedView picked;
    picked.uv = (in.grid + in.uv) / frames;
    picked.ray = in.quad_z;
    return picked;
}

// The atlases hold each value times its coverage (Mips.slang), so that a texel at the silhouette, which the filter
// mixes with the empty texels around it, keeps the value of the part that it covers. A value divided by its coverage
// is the value of what the texel covers. Each caller cuts out a coverage under ALPHA_CLAMP first, so the coverage is
// never 0.
float4 get_covered_value(float4 value, float coverage)
{
    return value / coverage;
}

// The normal of one view's texel, decoded in the view's own basis, in the mesh's space, times the texel's coverage.
float3 decode_view_normal(float2 encoded, float coverage, float3 ray)
{
    // The bake's NORMAL * vec3(-1.0, 1.0, -1.0) * 0.5 + 0.5, in Godot's view space with y up, times the coverage. The
    // atlas holds x and y (BC5): z is what is left of the length, which is the coverage here, and the encoded z
    // points away from the camera.
    float3 decoded = float3(encoded * 2.0 - coverage, 0.0);
    decoded.z = -sqrt(max(coverage * coverage - dot(decoded.xy, decoded.xy), 0.0));
    float3 godot_view_normal = decoded * float3(-1.0, 1.0, -1.0);
    FrameBasis basis = get_frame_basis(ray);
    return godot_view_normal.x * basis.x - godot_view_normal.y * basis.y + godot_view_normal.z * ray;
}

// The point of the mesh that the atlas's depth at uv places along the quad's view, behind the quad at the front of the
// bounds' sphere: the bake's depth is 0.5 plus the point's distance towards the camera over 2 times the radius.
float3 get_depth_offset_position(ImpostorVaryings in, GpuMesh mesh, float depth)
{
    float radius = length(mesh.aabb_half_extents);
    return in.local_position + in.quad_z * min((depth - 0.5) * 2.0 * radius - radius, 0.0);
}

// The depth of a point of the mesh's space in the view, which the pixel writes.
float get_ndc_depth(GpuView view, GpuInstance instance, float3 local)
{
    float4 clip = view.position_world_to_clip(mul(float4(local, 1.0), instance.world_from_local).xyz);
    return clip.z / clip.w;
}

// What a pixel of an impostor shows.
struct ImpostorSurface
{
    MaterialSurface surface;
    // The mesh's varyings, as the renderer's prepass and lighting take them, at the point that the depth places.
    MeshVaryings mesh;
    // That point, in the mesh's space.
    float3 local;
}

// fragment(): what the impostor shows at the pixel, or a discard where the picked view sees nothing.
ImpostorSurface get_impostor_surface(ImpostorVaryings in, WorldConstants world, GpuInstance instance, GpuMesh gpu_mesh)
{
    if (IsFadedOut(in.position.xy, in.fade))
        discard;

    GpuImpostor impostor = LoadImpostor(instance.mesh);
    PickedView picked = get_picked_view(impostor, in);
    // The level from the quad's own uv, which is the same in each view.
    float level = get_level(impostor, in.uv);
    float4 albedo = impostor.albedo.SampleLevel(impostor.sampler, picked.uv, level);
    float coverage = albedo.a;
    if (coverage < ALPHA_CLAMP)
        discard;

    float2 encoded_normal = impostor.normal.SampleLevel(impostor.sampler, picked.uv, level).xy;
    float atlas_depth = impostor.depth.SampleLevel(impostor.sampler, picked.uv, level).x;
    float4 orm = get_covered_value(impostor.orm.SampleLevel(impostor.sampler, picked.uv, level), coverage);
    float3 local_normal = decode_view_normal(encoded_normal, coverage, picked.ray);
    float3 world_normal = normalize(mul(local_normal, instance.local_from_world_transpose));

    ImpostorSurface shown;
    shown.local = get_depth_offset_position(in, gpu_mesh, atlas_depth / coverage);
    shown.mesh.position = in.position;
    shown.mesh.world_position = mul(float4(shown.local, 1.0), instance.world_from_local).xyz;
    shown.mesh.previous_world_position = mul(float4(shown.local, 1.0), instance.previous_world_from_local).xyz;
    shown.mesh.world_normal = world_normal;
    shown.mesh.world_tangent = float4(normalize(mul(float4(in.quad_x, 0.0), instance.world_from_local).xyz), 1.0);
    shown.mesh.uv = in.uv;
    shown.mesh.occlusion = 0.0;
    shown.mesh.instance_index = in.instance_index;
    shown.mesh.fade = in.fade;

    shown.surface.material = standard_material_new();
    shown.surface.material.base_color = float4(DecodeGamma(get_covered_value(albedo, coverage).rgb), 1.0);
    shown.surface.material.perceptual_roughness = orm.g;
    shown.surface.N = world_normal;
    shown.surface.occlusion = orm.r;
    shown.surface.material.diffuse_transmission =
        world.materials.Load<GpuMaterialProperties>(instance.material - MATERIAL_PROPERTIES_BYTES).diffuse_transmission;
    return shown;
}

public struct ImpostorPrepassTargets
{
    public PrepassTargets prepass;
    public float depth : SV_DepthLessEqual;
}

[shader("pixel")]
public ImpostorPrepassTargets DrawImpostorPrepassPixel(ImpostorVaryings in)
{
    ShadingConstants constants = LoadShadingConstants();
    GpuView view = LoadView(constants.draw);
    WorldConstants world = LoadWorld(constants.draw);
    GpuInstance instance = world.instances[in.instance_index];
    ImpostorSurface shown = get_impostor_surface(in, world, instance, world.meshes[instance.mesh]);
    ImpostorPrepassTargets out;
    out.prepass = CreatePrepassTargets(constants, view, world, instance, shown.mesh, shown.surface);
    // An impostor is a stand-in, not solid in the depths (the flags of DeferredRendering/GBuffer.slang).
    out.prepass.normal.a += NORMAL_FLAG_STAND_IN;
    out.depth = get_ndc_depth(view, instance, shown.local);
    return out;
}

// The depth of an impostor in a shadow map: fragment()'s discard, and the depth that the atlas places.
[shader("pixel")]
public float DrawImpostorDepthPixel(ImpostorVaryings in) : SV_DepthLessEqual
{
    if (IsFadedOut(in.position.xy, in.fade))
        discard;

    ShadingConstants constants = LoadShadingConstants();
    GpuView view = LoadView(constants.draw);
    WorldConstants world = LoadWorld(constants.draw);
    GpuInstance instance = world.instances[in.instance_index];
    GpuImpostor impostor = LoadImpostor(instance.mesh);
    PickedView picked = get_picked_view(impostor, in);
    float level = get_level(impostor, in.uv);
    float coverage = impostor.albedo.SampleLevel(impostor.sampler, picked.uv, level).a;
    if (coverage < ALPHA_CLAMP)
        discard;

    float depth = impostor.depth.SampleLevel(impostor.sampler, picked.uv, level).x / coverage;
    return get_ndc_depth(view, instance, get_depth_offset_position(in, world.meshes[instance.mesh], depth));
}
