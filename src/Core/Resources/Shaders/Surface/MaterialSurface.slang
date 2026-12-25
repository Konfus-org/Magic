// The surface that a renderer lights: Bevy's StandardMaterial and the normal of Bevy's PbrInput
// (crates/bevy_pbr/src/render/pbr_types.wesl, Bevy v0.20.1, MIT or Apache-2.0, THIRD-PARTY-NOTICES.md), made from the
// SurfaceOutputs that a material of the shader library's contract gives, and from the alpha mode and the transmission
// of its material asset. The material is evaluated at a fragment of a mesh as Bevy's pbr_fragment.wesl does, and
// Bevy's alpha_discard cuts out a masked material.
//
// Changes from the source: the fields of the features that Magic's materials do not have are left out. The alpha mode,
// the cutoff and the transmission come from the material asset, in the row before the material's struct.
module "Magic/Surface/MaterialSurface";
import Magic.Core.Math;
import Magic.Material.IMaterial;
import Magic.Shading.Mesh;
import Magic.Surface.Surface;
import Magic.View.View;
import Magic.World.World;

public static const uint STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT = 1u << 13u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS = 7u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_OPAQUE = 0u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK = 1u << 29u;
public static const uint STANDARD_MATERIAL_FLAGS_ALPHA_MODE_BLEND = 2u << 29u;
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

// The twin of GpuMaterialProperties in GpuMaterialProperties.cs: what the material asset says beyond its params, in the
// MATERIAL_PROPERTIES_BYTES before the row of the material's struct.
public struct GpuMaterialProperties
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

// The twin of PropertiesBytes in GpuMaterials.cs, which takes the size of the C# twin.
public static const uint MATERIAL_PROPERTIES_BYTES = sizeof(GpuMaterialProperties);

// The surface of a material's SurfaceOutputs, as Bevy's pbr_input_from_standard_material fills a StandardMaterial from
// its bindings.
public MaterialSurface ToMaterialSurface(SurfaceOutputs outputs, GpuMaterialProperties properties)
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

// Evaluates the instance's material at a fragment, with the alpha mode and the transmission of its material asset. The
// material gets the position relative to the camera, the normal and tangent in the world, and the uv with its
// derivatives, which the mip bias of an upscaled picture scales. The normal is Bevy's prepare_world_normal, with its
// winding_corrected_front_facing: a back face of a double-sided mesh takes the normal turned around, and a mirrored
// instance turns its faces around. The occlusion of the mesh's vertices (Vertex.occlusion) darkens the material's.
public MaterialSurface EvaluateMaterialSurface<TMaterial : IMaterial>(
    GpuView view, WorldConstants world, GpuInstance instance, MeshVaryings in, bool is_front)
{
    bool is_logically_front = is_front == ((instance.flags & MESH_FLAGS_SIGN_DETERMINANT_MODEL_3X3_BIT) != 0u);
    SurfaceInputs inputs;
    inputs.position = in.world_position - view.world_position;
    // Magic: a mesh can have no normal or no tangent, which are zero. No normal is the way up. No tangent stays zero,
    // and a zero tangent has no direction to bend the normal along.
    inputs.normal = NormalizeSafe(in.world_normal, float3(0.0, 1.0, 0.0)) * (is_logically_front ? 1.0 : -1.0);
    inputs.tangent = NormalizeSafe(in.world_tangent.xyz, float3(0.0));
    inputs.tangentSign = in.world_tangent.w;
    inputs.uv = in.uv;
    float scale = exp2(view.mip_bias);
    inputs.uvDdx = ddx(in.uv) * scale;
    inputs.uvDdy = ddy(in.uv) * scale;

    TMaterial material = world.materials.Load<TMaterial>(instance.material);
    GpuMaterialProperties properties =
        world.materials.Load<GpuMaterialProperties>(instance.material - MATERIAL_PROPERTIES_BYTES);
    SurfaceOutputs outputs = material.Evaluate(inputs);
    MaterialSurface surface = ToMaterialSurface(outputs, properties);
    surface.occlusion *= 1.0 - in.occlusion;
    return surface;
}

// Bevy's alpha_discard for a masked material: below the cutoff the fragment is discarded, else it is opaque.
public bool IsCutOut(MaterialSurface surface)
{
    return (surface.material.flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS)
            == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK
        && surface.material.base_color.a < surface.material.alpha_cutoff;
}
