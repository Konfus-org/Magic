// What the renderer's passes that shade a surface read, and the surface of a fragment of a mesh from its material with
// the renderer's specular anti-aliasing: a port of parts of Bevy's crates/bevy_pbr/src/prepass/prepass.wesl, Bevy
// v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md). Core's Surface/MaterialSurface.slang evaluates the material.
//
// Changes from the source:
// - The constants of a view come through the heap (ShadingConstants), where Bevy has bindings.
// - The roughness of a surface grows by the geometric specular anti-aliasing of Filament (SpecularAntiAliasing.slang).
module "DeferredRendering/Shading";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Material.IMaterial;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import DeferredRendering.Lights;
import Magic.Shading.Mesh;
import DeferredRendering.PbrFunctions;
import DeferredRendering.SpecularAntiAliasing;

// The twin of ShadingConstants in ShadingConstants.cs: what each pass of the shading of a view reads, at the heap id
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
    public TextureRef metalness;
    public TextureRef emissive;
}

public ShadingConstants LoadShadingConstants() { return LoadConstants<ShadingConstants>(); }

public GpuLights LoadLights(ShadingConstants constants) { return LoadConstants<GpuLights>(constants.lights); }

// Evaluates the instance's material at a fragment (EvaluateMaterialSurface in Surface/MaterialSurface.slang), with the
// roughness of the geometric specular anti-aliasing.
public MaterialSurface EvaluateMaterial<TMaterial : IMaterial>(
    GpuView view, WorldConstants world, GpuInstance instance, MeshVaryings in, bool is_front)
{
    MaterialSurface surface = EvaluateMaterialSurface<TMaterial>(view, world, instance, in, is_front);

    // Filament's getRoughnessPixelParams with GEOMETRIC_SPECULAR_AA: the roughness grows where the geometric normal
    // turns fast across the pixel.
    surface.material.perceptual_roughness = normal_filtering(
        compute_kernel_roughness(NormalizeSafe(in.world_normal, float3(0.0, 1.0, 0.0)), float2(view.render_scale)),
        surface.material.perceptual_roughness);
    return surface;
}
