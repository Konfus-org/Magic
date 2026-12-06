// The vertex stage of the prepass and of the forward passes: a port of the vertex of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl, with crates/bevy_pbr/src/render/mesh.wesl and forward_io.wesl, Bevy v0.20.1,
// MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the vertex is read from the scene's pool by its index, as Magic has no vertex input; the
// instance is the draw's first instance, as each indirect draw draws one; and there are no skins or morph targets.
module "ForwardRendering/Mesh";
import Core.Heap;
import Core.Pass;
import Material.IMaterial;
import Surface.Surface;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Lights;
import ForwardRendering.PbrFunctions;
import ForwardRendering.SpecularAntiAliasing;

// The twin of ForwardConstants in Passes.cs: what each draw of a view reads, at the heap id of the pass header's x.
public struct ForwardConstants
{
    public uint view;
    public uint lights;
    public uint scene;
    // The part of the frame that the forward pass shows in place of the picture, as DebugView in C# numbers it.
    public uint debug_view;
    public LightingFeatures features;
    // The time of the app in seconds, which a failure flashes by.
    public float time_sec;
    // The slots of the view's lists of draws: the index of the instance that each instance id of a draw draws.
    public ArrayRef<uint> instance_slots;
    // What the prepass wrote of the view, which the deferred lighting reads: Bevy's deferred_prepass_texture.
    public TextureRef depth;
    public TextureRef normals;
    public TextureRef deferred_base;
    public TextureRef deferred_properties;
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

public ForwardConstants LoadForwardConstants() { return LoadConstants<ForwardConstants>(); }

public GpuView LoadView(ForwardConstants constants) { return LoadConstants<GpuView>(constants.view); }

public SceneConstants LoadScene(ForwardConstants constants) { return LoadConstants<SceneConstants>(constants.scene); }

// The bit of an instance id that names an instance itself, as a draw that the CPU sorts writes it, not a slot.
public static const uint DIRECT_INSTANCE_BIT = 0x80000000u;

// The index of the instance that a draw's instance id draws: the instance in that slot of the culling's lists, or the
// instance itself when the id has DIRECT_INSTANCE_BIT.
public uint GetInstanceIndex(ForwardConstants constants, uint instance_id)
{
    if ((instance_id & DIRECT_INSTANCE_BIT) != 0u)
        return instance_id & ~DIRECT_INSTANCE_BIT;
    return constants.instance_slots[instance_id];
}

public Lights LoadLights(ForwardConstants constants) { return LoadConstants<Lights>(constants.lights); }

// The vertex is SV_VulkanVertexID, Vulkan's VertexIndex: the index plus the draw's vertex offset, which is the mesh's
// place in the scene's vertices. Slang's SV_VertexID subtracts the offset, as D3D's does. The shadow maps draw with
// this entry too.
[shader("vertex")]
public MeshVaryings DrawMeshVertex(uint vertex_index : SV_VulkanVertexID, uint instance_id : SV_VulkanInstanceID)
{
    return GetMeshVaryings(vertex_index, instance_id);
}

// The body of DrawMeshVertex, for the vertex entries of other passes: Slang cannot call one entry from another.
public MeshVaryings GetMeshVaryings(uint vertex_index, uint instance_id)
{
    ForwardConstants constants = LoadForwardConstants();
    uint instance_index = GetInstanceIndex(constants, instance_id);
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[instance_index];
    Vertex vertex = scene.vertices[vertex_index];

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

// Evaluates the instance's material at a fragment, with the alpha mode and the transmission of its material asset,
// and the roughness of the geometric specular anti-aliasing.
public MaterialSurface EvaluateMaterial<TMaterial : IMaterial>(GpuView view, SceneConstants scene, GpuInstance instance, MeshVaryings in, bool is_front)
{
    TMaterial material = scene.materials.Load<TMaterial>(instance.material);
    MaterialProperties properties = scene.materials.Load<MaterialProperties>(instance.material - MATERIAL_PROPERTIES_BYTES);
    SurfaceOutputs outputs = material.Evaluate(CreateSurfaceInputs(view, in, is_front, instance.flags));
    MaterialSurface surface = ToMaterialSurface(outputs, properties);

    // Filament's getRoughnessPixelParams with GEOMETRIC_SPECULAR_AA: the roughness grows where the geometric normal
    // turns fast across the pixel.
    surface.material.perceptual_roughness = normal_filtering(
        compute_kernel_roughness(normalize(in.world_normal)),
        surface.material.perceptual_roughness);
    return surface;
}

// Bevy's alpha_discard for a masked material: below the cutoff the fragment is discarded, else it is opaque.
public bool IsCutOut(MaterialSurface surface)
{
    return (surface.material.flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS) == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK
        && surface.material.base_color.a < surface.material.alpha_cutoff;
}

// The world normal of a fragment: Bevy's prepare_world_normal, with its winding_corrected_front_facing. A back face of
// a double-sided mesh takes the normal turned around, and a mirrored instance turns its faces around.
public float3 GetWorldNormal(MeshVaryings in, bool is_front, uint mesh_flags)
{
    bool is_logically_front = is_front == ((mesh_flags & MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT) != 0u);
    return normalize(in.world_normal) * (is_logically_front ? 1.0 : -1.0);
}

// What a material of the shader library's contract gets at a fragment of a mesh: the position relative to the camera,
// the normal and tangent in the world, and the uv with its derivatives, which the mip bias of an upscaled picture
// scales.
public SurfaceInputs CreateSurfaceInputs(GpuView view, MeshVaryings in, bool is_front, uint mesh_flags)
{
    SurfaceInputs inputs;
    inputs.position = in.world_position - view.world_position;
    inputs.normal = GetWorldNormal(in, is_front, mesh_flags);
    inputs.tangent = normalize(in.world_tangent.xyz);
    inputs.tangentSign = in.world_tangent.w;
    inputs.uv = in.uv;
    float scale = exp2(view.mip_bias);
    inputs.uvDdx = ddx(in.uv) * scale;
    inputs.uvDdy = ddy(in.uv) * scale;
    return inputs;
}
