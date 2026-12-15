// What the renderer's passes that shade a surface read, and the surface of a fragment of a mesh from its material: a
// port of parts of Bevy's crates/bevy_pbr/src/prepass/prepass.wesl and render/pbr_fragment.wesl, Bevy v0.20.1, MIT
// or Apache-2.0 (THIRD-PARTY-NOTICES.md).
module "DeferredRendering/Shading";
import Core.Heap;
import Core.Pass;
import Material.IMaterial;
import Surface.Surface;
import Surface.MaterialSurface;
import View.View;
import World.World;
import DeferredRendering.Lights;
import Shading.Mesh;
import DeferredRendering.PbrFunctions;
import DeferredRendering.SpecularAntiAliasing;

// The twin of ShadingConstants in Constants.cs: what each pass of the shading of a view reads, at the heap id
// of the pass header's x. It starts with Core's DrawConstants, which the vertex stage reads.
public struct ShadingConstants
{
    public DrawConstants draw;
    public uint lights;
    // The debug view that the shading draws in place of the light: DebugView of DeferredRendering/GBuffer.slang, 0
    // for none.
    public uint debug_view;
    public LightingFeatures features;
    // The time of the app in seconds, which a failure flashes by.
    public float time_sec;
    // What the prepass wrote of the view, which the shading reads: Bevy's deferred_prepass_texture.
    public TextureRef depth;
    public TextureRef normal;
    public TextureRef albedo;
    public TextureRef metallic;
    public TextureRef emission;
}

public ShadingConstants LoadShadingConstants() { return LoadConstants<ShadingConstants>(); }

public GpuLights LoadLights(ShadingConstants constants) { return LoadConstants<GpuLights>(constants.lights); }

// Evaluates the instance's material at a fragment, with the alpha mode and the transmission of its material asset,
// and the roughness of the geometric specular anti-aliasing. The material gets the position relative to the camera,
// the normal and tangent in the world, and the uv with its derivatives, which the mip bias of an upscaled picture
// scales. The normal is Bevy's prepare_world_normal, with its winding_corrected_front_facing: a back face of a
// double-sided mesh takes the normal turned around, and a mirrored instance turns its faces around.
public MaterialSurface EvaluateMaterial<TMaterial : IMaterial>(GpuView view, WorldConstants world, GpuInstance instance, MeshVaryings in, bool is_front)
{
    bool is_logically_front = is_front == ((instance.flags & MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT) != 0u);
    SurfaceInputs inputs;
    inputs.position = in.world_position - view.world_position;
    inputs.normal = normalize(in.world_normal) * (is_logically_front ? 1.0 : -1.0);
    inputs.tangent = normalize(in.world_tangent.xyz);
    inputs.tangentSign = in.world_tangent.w;
    inputs.uv = in.uv;
    float scale = exp2(view.mip_bias);
    inputs.uvDdx = ddx(in.uv) * scale;
    inputs.uvDdy = ddy(in.uv) * scale;

    TMaterial material = world.materials.Load<TMaterial>(instance.material);
    GpuMaterialProperties properties = world.materials.Load<GpuMaterialProperties>(instance.material - MATERIAL_PROPERTIES_BYTES);
    SurfaceOutputs outputs = material.Evaluate(inputs);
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
