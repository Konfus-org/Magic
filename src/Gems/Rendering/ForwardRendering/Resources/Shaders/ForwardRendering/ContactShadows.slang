// The contact shadows of the sun: a port of Bevy's calculate_contact_shadow in crates/bevy_pbr/src/render/
// pbr_functions.wesl and its ContactShadows settings in crates/bevy_pbr/src/contact_shadows.rs, Bevy v0.20.1, MIT or
// Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md). From each pixel, a short ray marches the prepass depth towards
// the light; what it passes through casts a shadow that the shadow map is too coarse to hold, where two surfaces meet.
//
// Changes from the source:
// - The march runs in a compute pass of its own, one thread for each pixel, between the prepass and the forward pass,
//   and writes the light's part into a mask that the forward shading reads (get_contact_shadow). Bevy marches in the
//   forward shading, which here draws into the depth that the march reads.
// - Only the directional light of the view, the sun or the moon, has contact shadows.
// - The noise is Bevy's interleaved gradient noise of the frame, not its blue noise texture.
// - The forward shading takes no contact shadow on a face that points away from the light (apply_pbr_lighting), so a
//   round mesh does not show its faces as steps along the edge of the light.
// - The mask has half the view's size: a pixel of the mask marches from the pixel of the view at 2 times its place,
//   and holds the view-space depth of that pixel beside the light. get_contact_shadow brings the light to the pixel
//   of the surface with the depth weights of Filament's evaluateSSAO (ForwardRendering/HalfSize.slang), as Filament
//   brings its half-size ambient occlusion to the picture.
// - A surface that the prepass does not draw, such as glass, takes no contact shadow. Bevy marches from each such
//   surface in its own shading; the mask here holds only the march from the surface in the prepass depth.
module "ForwardRendering/ContactShadows";
import Core.Noise;
import Core.Heap;
import Core.Pass;
import ForwardRendering.HalfSize;
import ForwardRendering.View;
import ForwardRendering.Raymarch;
import ForwardRendering.Transmission;

// The twin of ContactShadowConstants in GpuRows.cs.
public struct ContactShadowConstants
{
    public ViewRef view;
    // The prepass depth and its samplers.
    public DepthInputs depth;
    // The mask that the pass writes, as a storage image of half the view's size: r is 1 lit and 0 in a contact
    // shadow, g the view-space depth of the pixel that it marched from.
    public uint mask;
    // The direction to the light, in the world.
    public float3 direction_to_light;
    // Bevy's ContactShadows: the steps of the march, the thickness of each depth, and the ray's length in metres.
    public uint linear_steps;
    public float thickness;
    public float length;
    public uint frame_count;
}

[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_contact_shadows(uint3 id : SV_DispatchThreadID)
{
    ContactShadowConstants constants = LoadConstants<ContactShadowConstants>();
    StorageRef mask = { constants.mask, 0u };
    uint2 size = mask.GetSize();
    if (any(id.xy >= size))
        return;

    // The sky has no surface to shadow. Its depth is the largest that the mask holds, so no surface takes its value.
    uint2 pixel = id.xy * 2u;
    float depth = constants.depth.depth_prepass_texture.Load(pixel, 0u).r;
    if (depth <= 0.0)
    {
        mask.Store(id.xy, float4(1.0, 65504.0, 0.0, 0.0));
        return;
    }

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float2 frag_coord = float2(pixel) + 0.5;
    float3 world_position = view.position_ndc_to_world(view.frag_coord_to_ndc(float4(frag_coord, depth, 1.0)));

    float2 depth_size = float2(constants.depth.depth_prepass_texture.GetSize(0u));
    DepthRayMarch rm = depth_ray_march_new_from_depth(depth_size);
    depth_ray_march_from_cs(rm, view.position_world_to_ndc(world_position));
    depth_ray_march_to_ws(rm, view, world_position + constants.direction_to_light * constants.length);
    rm.linear_steps = constants.linear_steps;
    rm.depth_thickness_linear_z = constants.thickness;
    rm.march_behind_surfaces = true;
    rm.jitter = GetInterleavedGradientNoise(frag_coord, constants.frame_count);

    float light = 1.0;
    DepthRayMarchResult result = depth_ray_march_march(constants.depth, view, rm);
    if (result.hit)
        light = saturate((result.hit_penetration_frac - 0.5) / (1.0 - 0.5));

    mask.Store(id.xy, float4(light, view.position_world_to_view(world_position).z, 0.0, 0.0));
}

// The part of the directional light that reaches the pixel past the contact shadows; 1 without a mask.
public float get_contact_shadow(TextureRef mask, GpuView view, float2 frag_coord, float3 world_position)
{
    if (mask.id == 0u)
        return 1.0;

    float view_depth = view.position_world_to_view(world_position).z;
    HalfSizeTaps taps = GetHalfSizeTaps(int2(frag_coord), int2(mask.GetSize(0u)));
    float light = 0.0;
    float total = 0.0;
    for (uint i = 0u; i < 4u; i++)
    {
        float2 tap = mask.Load(taps.pixels[i], 0u).rg;
        float w = GetHalfSizeWeight(taps.bilinear[i], view_depth, tap.g);
        light += tap.r * w;
        total += w;
    }

    return light / total;
}
