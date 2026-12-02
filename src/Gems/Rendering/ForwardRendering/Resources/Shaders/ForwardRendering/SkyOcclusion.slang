// How much of the sky's light reaches a point from above, through the constants of a sky occlusion gem. Without that
// gem, every point sees the whole sky.
//
// The SkyOcclusion gem fills it with the World Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4:
// Black Flag: Lighting, Weather and Atmospheric Effects", Ubisoft, 2014, slides 41 to 43; first shown in St-Amour,
// "Rendering Assassin's Creed III", GDC 2013): the height of the scene seen from above, blurred, gives the height of
// the occluders over a point, sampled at an offset along the XY of its normal. The occlusion scales the sky's light
// alone, as the slides apply it to the sky's ambient light only.
//
// A porous surface, such as foliage, takes Far Cry 4's height fade instead (McAuley, "Rendering the World of Far Cry 4",
// GDC 2015, slide 29: "Fade to visible depending on height above terrain"): the sky is hidden at the height of the solid
// surfaces under it, and seen at the height of the top of what covers it. The slide gives no curve; the fade here is
// linear between the two, which is a reading of it.
//
// A solid point under what covers it sees no sky, however thin the cover. The blur and the falloff let a point within
// the falloff under the top of a thin roof see part of the sky, so a ceiling at the ridge and a wall at the roof's
// seam lit up. The heights before the blur tell a point on top of a surface from a point under it: the point is under
// a cover when the lowest of the four texels around it is more than twice UnderBias over it. That test is Magic's;
// the talk does not give it.
module "ForwardRendering/SkyOcclusion";
import Core.Heap;
import Core.Pass;

// The heap id of the constants of the sky's occlusion; 0 when no gem makes it.
public struct SkyOcclusionRef
{
    public uint id;
}

// The twin of SkyOcclusionConstants in the SkyOcclusion gem's Renderer.cs.
public struct SkyOcclusionConstants
{
    // The height in metres of the highest surface over each texel, blurred.
    public TextureRef heights;
    // Linear, clamped.
    public SamplerRef height_filter;
    // The world x and z of the map's corner at uv 0.
    public float2 world_min;
    // 1 over the metres that the map covers along x and along z.
    public float inverse_extent;
    // The metres along the XY of the normal (world x and z) at which the height is sampled.
    public float normal_offset;
    // The metres under the occluder's height over which the sky goes from seen to hidden.
    public float falloff;
    // The height in metres of the highest solid surface over each texel, blurred: what a porous surface fades from.
    public TextureRef solid_heights;
    // The height in metres of the highest surface over each texel, before the blur.
    public TextureRef raw_heights;
    // The texels on a side of each map.
    public uint size;
    // The metres under the top of a cover within which a point still counts as that top.
    public float under_bias;
}

// The lowest of the four texels of the heights before the blur around uv: the height of the cover over the point, as
// low as the texels near it let it be, so a point on top of a surface is not under its own texel.
float get_cover(SkyOcclusionConstants constants, float2 uv)
{
    int last = int(constants.size) - 1;
    int2 corner = int2(floor(uv * float(constants.size) - 0.5));
    float cover = 1e30;
    for (int i = 0; i < 4; i++)
    {
        int2 texel = clamp(corner + int2(i & 1, i >> 1), int2(0), int2(last));
        cover = min(cover, constants.raw_heights.Load(uint2(texel), 0u).r);
    }

    return cover;
}

// The part of the sky's light that reaches a point with normal N, from 0 to 1. A porous point fades from the solid
// surfaces under it to the top of what covers it. N is the normal of the mesh, as for a shadow's normal offset: a
// normal from a normal map can point along a wall and move the sample past the wall's end, where nothing covers it.
// The reflections pass has no normal of the mesh, so it gives the normal of its gbuffer.
public float get_sky_occlusion(SkyOcclusionRef occlusion, float3 world_position, float3 N, bool is_porous)
{
    if (occlusion.id == 0u)
        return 1.0;

    SkyOcclusionConstants constants = LoadConstants<SkyOcclusionConstants>(occlusion.id);
    float2 uv = (world_position.xz + N.xz * constants.normal_offset - constants.world_min) * constants.inverse_extent;
    // A surface that faces down also moves down along its normal, away from what covers it, as a normal offset moves a
    // receiver (Holbert, "Normal Offset Shadows", GDC 2011). A ceiling under a ridge would else take the height of the
    // far slope, which the offset along XY reaches, and see the sky. A wall and a floor keep their height.
    world_position.y += min(N.y, 0.0) * constants.normal_offset;
    if (any(uv < 0.0) || any(uv > 1.0))
        return 1.0;

    float height = constants.heights.SampleLevel(constants.height_filter, uv, 0.0).r;
    if (is_porous)
    {
        float solid = constants.solid_heights.SampleLevel(constants.height_filter, uv, 0.0).r;
        return saturate((world_position.y - solid) / max(height - solid, constants.falloff));
    }

    float talk = saturate(1.0 - (height - world_position.y) / constants.falloff);
    // A point that the talk hides already needs no cover.
    if (talk <= 0.0)
        return 0.0;

    float under = get_cover(constants, uv) - world_position.y;
    float uncovered = saturate(2.0 - under / max(constants.under_bias, 1e-4));

    return min(talk, uncovered);
}
