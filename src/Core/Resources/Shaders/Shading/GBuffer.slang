// The G-buffer of a view, as a renderer's prepass writes it and the passes after it read it: the targets of each
// surface, and the debug views of the shading. A port of the fragment of Bevy's crates/bevy_pbr/src/prepass/prepass.wesl
// and deferred_gbuffer_from_pbr_input of crates/bevy_pbr/src/deferred/functions.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
module "Shading/GBuffer";
import Core.Heap;
import Scene.MaterialSurface;
import Scene.View;
import Scene.Scene;
import Shading.Mesh;
import Shading.Failures;

// The parts of a surface that a debug view shows, as SurfaceDebugView in RenderRecords.cs of Core numbers them.
public enum DebugView : uint
{
    Final = 0,
    Albedo = 1,
    Normal = 2,
    Roughness = 3,
    Metalness = 4,
    Occlusion = 5,
    // What a white diffuse surface reflects of the light that reaches it indirectly, as Cycles' Diffuse Indirect pass.
    IndirectDiffuse = 6,
    Emissive = 7,
    // The base colour with the light the surface gives off, with no other light.
    Unlit = 8,
    // All the light that a white, rough, non-metal surface reflects.
    LightingOnly = 9,
    // The views of the images of SurfaceImages.cs, which the gems that write them register.
    EnvironmentVisibility = 10,
    SurfaceOcclusion = 12,
    BentNormal = 13,
    // The part of the directional light that reaches each surface (DirectionalVisibility).
    DirectionalVisibility = 15,
}

public struct PrepassTargets
{
    // Bevy's normal prepass: the world normal as n * 0.5 + 0.5. The alpha, of 2 bits, holds Bevy's deferred flags:
    // NORMAL_FLAG_POROUS for a porous instance (MESH_FLAGS_POROUS_BIT), and NORMAL_FLAG_STAND_IN for a surface that is
    // not solid in the depths, such as a proxy that its gem writes.
    public float4 normal : SV_Target0;
    // Bevy's motion vector prepass: the motion of the fragment since the last frame, in UV units.
    public float2 motion_vector : SV_Target1;
    // Bevy's deferred gbuffer's first word: the base colour in sRGB and the perceptual roughness.
    public float4 surface_base : SV_Target2;
    // Bevy's deferred gbuffer's third word: the reflectance, the metallic and the occlusion, and the diffuse
    // transmission, which Bevy's deferred gbuffer does not hold.
    public float4 surface_properties : SV_Target3;
    // Bevy's deferred gbuffer's second word, the emissive light, in the view's picture: the deferred lighting adds the
    // other light to it.
    public float4 emissive : SV_Target4;
}

// The flags in the alpha of the normal target, whose 2 bits hold 0, 1/3, 2/3 and 1.
public static const float NORMAL_FLAG_STAND_IN = 1.0 / 3.0;
public static const float NORMAL_FLAG_POROUS = 2.0 / 3.0;

// Whether the alpha of the normal target holds NORMAL_FLAG_POROUS.
public bool is_porous_normal_flag(float alpha)
{
    return alpha > 0.5;
}

// Whether the alpha of the normal target holds a flag: the surface is porous or a stand-in, so it is not solid in the
// depths, and a pass that rebuilds the surfaces from the depths leaves it.
public bool is_not_solid_normal_flag(float alpha)
{
    return alpha > 1.0 / 6.0;
}

// The prepass targets of a surface that a material gave at a fragment. A gem that draws its own surfaces, such as
// proxies, calls it with the surface that it found.
public PrepassTargets WritePrepass(
    DrawConstants constants,
    GpuView view,
    SceneConstants scene,
    GpuInstance instance,
    MeshVaryings in,
    MaterialSurface surface)
{
    // A failure of the instance's model, material or texture flashes over its surface, with its text.
    ApplyFailure(view, scene, instance, in.position.xy, constants.time_sec, surface);

    float porous = (instance.flags & MESH_FLAGS_POROUS_BIT) != 0u ? NORMAL_FLAG_POROUS : 0.0;
    PrepassTargets out;
    out.normal = float4(surface.N * 0.5 + float3(0.5), porous);

    float4 clip_position_t = mul(float4(in.world_position, 1.0), view.unjittered_clip_from_world);
    float2 clip_position = clip_position_t.xy / clip_position_t.w;
    float4 previous_clip_position_t = mul(float4(in.previous_world_position, 1.0), view.prev_unjittered_clip_from_world);
    float2 previous_clip_position = previous_clip_position_t.xy / previous_clip_position_t.w;
    // These motion vectors are used as offsets to UV positions and are stored in the range -1,1 to allow offsetting
    // from the one corner to the diagonally-opposite corner in UV coordinates, in either direction. A difference
    // between diagonally-opposite corners of clip space is in the range -2,2, so this needs to be scaled by 0.5. And
    // the V direction goes down where clip space y goes up, so y needs to be flipped.
    out.motion_vector = (clip_position - previous_clip_position) * float2(0.5, -0.5);

    // deferred_gbuffer_from_pbr_input: only monochrome occlusion and specular are supported, through Rec. 709's
    // luminance coefficients.
    StandardMaterial material = surface.material;
    float3 rec_709_coeffs = float3(0.2126, 0.7152, 0.0722);
    float reflectance = dot(material.reflectance, rec_709_coeffs);
    float3 base_color_srgb = pow(material.base_color.rgb, float3(1.0 / 2.2));
    out.surface_base = float4(base_color_srgb, material.perceptual_roughness);
    out.surface_properties = float4(reflectance, material.metallic, surface.occlusion, material.diffuse_transmission);

    // The emissive light, as the view shows it: the light of apply_pbr_lighting in the final picture, the emissive
    // colour alone in the debug views that show it, and none in the other debug views. The light is scaled by the
    // exposure, since Bevy's emissive is in nits.
    DebugView debug_view = (DebugView)constants.debug_view;
    float3 emissive = float3(0.0);
    if (debug_view == DebugView.Final)
        emissive = material.emissive.rgb * lerp(1.0, view.exposure, material.emissive.a);
    else if (debug_view == DebugView.Emissive || debug_view == DebugView.Unlit)
        emissive = material.emissive.rgb;
    out.emissive = float4(emissive, 1.0);
    return out;
}

// Reads the surface that the prepass wrote at a pixel from the G-buffer's targets: what WritePrepass keeps of it, as
// Bevy's pbr_input_from_deferred_gbuffer reads it back. The material has no emissive light, as the prepass wrote it
// into the picture. N is the normal of the normal map, in the world.
public MaterialSurface ReadGBuffer(TextureRef surface_base, TextureRef surface_properties, TextureRef normals, int2 pixel)
{
    float4 base_rough = surface_base.Load(pixel, 0);
    float4 props = surface_properties.Load(pixel, 0);
    float4 normal = normals.Load(pixel, 0);
    MaterialSurface surface;
    surface.material = standard_material_new();
    surface.material.base_color = float4(pow(base_rough.rgb, float3(2.2)), 1.0);
    surface.material.perceptual_roughness = base_rough.a;
    surface.material.emissive = float4(0.0);
    surface.material.reflectance = float3(props.r);
    surface.material.metallic = props.g;
    surface.occlusion = props.b;
    surface.material.diffuse_transmission = props.a;
    surface.N = normalize(normal.xyz * 2.0 - 1.0);
    return surface;
}
