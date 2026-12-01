// The surface that the forward renderer lights: Bevy's StandardMaterial and the normal of Bevy's PbrInput
// (crates/bevy_pbr/src/render/pbr_types.wesl, Bevy v0.20.1, MIT or Apache-2.0, THIRD-PARTY-NOTICES.md), made from the
// SurfaceOutputs that a material of the shader library's contract gives, and from the alpha mode and the transmission
// of its material asset.
//
// Changes from the source: the fields of the features that Magic's materials do not have are left out. The alpha mode,
// the cutoff and the transmission come from the material asset, in the row before the material's struct.
module "ForwardRendering/MaterialSurface";
import Core.Heap;
import Surface.Surface;

public static const uint STANDARD_MATERIAL_FLAGS_DOUBLE_SIDED_BIT = 1u << 4u;
public static const uint STANDARD_MATERIAL_FLAGS_UNLIT_BIT = 1u << 5u;
public static const uint STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT = 1u << 13u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS = 7u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_OPAQUE = 0u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK = 1u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_BLEND = 2u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_PREMULTIPLIED = 3u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_ADD = 4u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MULTIPLY = 5u << 29u;

// Bevy's StandardMaterial, without the fields of the features that Magic's materials do not have.
public struct StandardMaterial
{
    public float4 base_color;
    public float4 emissive;
    public float4 attenuation_color;
    public float3 reflectance;
    public float perceptual_roughness;
    public float metallic;
    public float diffuse_transmission;
    public float specular_transmission;
    public float thickness;
    public float ior;
    public float attenuation_distance;
    public uint flags;
    public float alpha_cutoff;
}

// Bevy's standard_material_new.
public StandardMaterial standard_material_new()
{
    StandardMaterial material;
    // NOTE: Keep in-sync with src/pbr_material.rs!
    material.base_color = float4(1.0, 1.0, 1.0, 1.0);
    material.emissive = float4(0.0, 0.0, 0.0, 1.0);
    material.perceptual_roughness = 0.5;
    material.metallic = 0.00;
    material.reflectance = float3(0.5);
    material.diffuse_transmission = 0.0;
    material.specular_transmission = 0.0;
    material.thickness = 0.0;
    material.ior = 1.5;
    material.attenuation_distance = 1.0;
    material.attenuation_color = float4(1.0, 1.0, 1.0, 1.0);
    material.flags = STANDARD_MATERIAL_FLAGS_ALPHA_MODE_OPAQUE;
    material.alpha_cutoff = 0.5;
    return material;
}

// The surface to light: the material, the normal that lights it, and how much a texture of the material occludes the
// light that is not direct.
public struct MaterialSurface
{
    public StandardMaterial material;
    public float3 N;
    public float occlusion;
}

// The twin of GpuMaterialProperties in Materials.cs: what the material asset says beyond its params, in the
// MATERIAL_PROPERTIES_BYTES before the row of the material's struct.
public struct MaterialProperties
{
    // The alpha mode, as Bevy's STANDARD_MATERIAL_FLAGS_ALPHA_MODE_* shifted down to bit 0.
    public uint alpha_mode;
    public float alpha_cutoff;
    // Below 0: one less the surface's alpha, for a translucent material shader.
    public float specular_transmission;
    public float diffuse_transmission;
    public float thickness;
    public float ior;
    // Infinite for no attenuation.
    public float attenuation_distance;
    public uint pad;
    public float4 attenuation_color;
}

public static const uint MATERIAL_PROPERTIES_BYTES = 48u;

// The surface of a material's SurfaceOutputs, as Bevy's pbr_input_from_standard_material fills a StandardMaterial from
// its bindings.
public MaterialSurface ToMaterialSurface(SurfaceOutputs outputs, MaterialProperties properties)
{
    MaterialSurface surface;
    surface.material = standard_material_new();
    surface.material.base_color = float4(outputs.baseColor, outputs.alpha);
    surface.material.perceptual_roughness = outputs.roughness;
    surface.material.metallic = outputs.metalness;
    surface.material.emissive = float4(outputs.emissive, 1.0);
    surface.material.flags = properties.alpha_mode << 29u;
    surface.material.alpha_cutoff = properties.alpha_cutoff;
    surface.material.specular_transmission = properties.specular_transmission < 0.0
        ? saturate(1.0 - outputs.alpha)
        : properties.specular_transmission;
    surface.material.diffuse_transmission = properties.diffuse_transmission;
    surface.material.thickness = properties.thickness;
    surface.material.ior = properties.ior;
    surface.material.attenuation_distance = properties.attenuation_distance;
    surface.material.attenuation_color = properties.attenuation_color;
    // Bevy's as_bind_group_shader_type: a finite attenuation distance turns the attenuation on.
    if (!isinf(properties.attenuation_distance))
        surface.material.flags |= STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT;
    surface.N = outputs.normal;
    surface.occlusion = outputs.occlusion;
    return surface;
}
