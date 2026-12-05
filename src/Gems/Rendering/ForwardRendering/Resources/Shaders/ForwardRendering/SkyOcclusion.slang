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
//
// With SkyOcclusion.IsHorizonOn, a solid point takes the part of the sky that it sees in place of the talk's fade:
// - A point in the open reads the horizons that the gem baked for its texels; a point under a cover marches itself.
// - The march over the heights and the horizon angle of each direction are a port of _svf_cpu of
//   xrspatial/sky_view_factor.py, xarray-spatial, commit a796dbf79ec813b682cd45c3899ab41ad89800be, MIT
//   (THIRD-PARTY-NOTICES.md of the SkyOcclusion gem), after Zaksek, Ostir and Kokalj, "Sky-View Factor as a Relief
//   Visualization Technique", Remote Sensing, 2011. Changes from that source:
//   - Under a cover it runs for a point of a surface at its own height, not for each cell at the cell's height.
//   - The steps grow with the square of their index, so that a few steps reach far, where the source steps one cell.
//   - The heights are read with the linear filter, where the source rounds to a cell.
//   - It keeps the largest tangent, and takes one arc tangent for each direction, where the source takes one each step.
//   - The arc of each direction is weighted by the surface's normal (below), where the source takes 1 - sin(horizon).
// - The weight of an arc by the normal is the slice integral of XeGTAO_MainPass, Source/Rendering/Shaders/XeGTAO.hlsli,
//   Intel XeGTAO 1.30, commit a5b1686c, MIT (THIRD-PARTY-NOTICES.md of the SkyOcclusion gem), with the zenith in the
//   place of its view vector. The sum is divided by the same sum with no occluder, so a wall with nothing before it sees all of its sky.
// - The thin cover is Magic's own, with no source: a height map holds one height for each texel, so what covers a point
//   reads as solid down to the ground. A point under a cover takes the cover as a sheet at its height: the sky shows
//   between the far horizon and the edge of the sheet. A cover that does not end within the reach hides the sky.
//   The map holds no walls, so the sky also shows under a roof through its walls. A volume with a
//   SkyOcclusionEffect blocks that (ForwardRendering/SkyOcclusionEffect.slang).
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
    // 1 when a solid point takes the part of the sky that it sees from the horizons of the heights around it.
    public uint is_horizon_on;
    // The metres from a point to the last step of the march along each direction.
    public float horizon_reach;
    // The steps of the march along each direction.
    public uint horizon_steps;
    // The horizon of each texel at its own height, as the tangent of its elevation: directions 0 to 3, and 4 to 7.
    // The gem bakes them when it draws the heights (SkyOcclusion/BakeHorizons.slang).
    public TextureRef horizons_first;
    public TextureRef horizons_last;
}

static const float HALF_PI = 1.5707963267948966;
static const float PI = 3.141592653589793;
// The directions of the march, evenly spaced around the point. They are fixed, so the result holds no noise.
static const uint HORIZON_DIRECTIONS = 8u;
// The halvings of the distance between the last step under a cover and the first step past it, to find its edge.
static const uint COVER_EDGE_STEPS = 3u;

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

// XeGTAO's slice integral: the part of a slice from the axis to `angle` that a surface takes, weighted by the cosine
// to its normal. `n` is the angle from the axis to the normal projected into the slice.
float get_arc_integral(float angle, float n, float cos_n)
{
    return (cos_n + 2.0 * angle * sin(n) - cos(2.0 * angle - n)) / 4.0;
}

// The weight of the sky between two angles from the zenith, on one side of a slice, for a surface whose projected
// normal is `n` from the zenith: the arc is held to the half circle that the surface faces.
float get_sky_arc(float from_zenith, float to_zenith, float n, float cos_n)
{
    float low = max(0.0, n - HALF_PI);
    float high = min(PI, n + HALF_PI);
    float from = clamp(from_zenith, low, max(low, high));
    float to = clamp(to_zenith, low, max(low, high));
    if (to <= from)
        return 0.0;

    return get_arc_integral(to, n, cos_n) - get_arc_integral(from, n, cos_n);
}

// The height over a place of the map for the march: the heights before the blur, with the linear filter. The blur
// makes a ramp of 3 texels at the edge of a roof, and a step on that ramp read as a sheet just over the point.
float sample_height(SkyOcclusionConstants constants, float2 uv)
{
    return constants.raw_heights.SampleLevel(constants.height_filter, uv, 0.0).r;
}

// What the four texels around a point give it.
struct OpenPart
{
    // How much of the point is in the open, from 0 under a cover to 1.
    float uncovered;
    // The baked horizons of the texels at the point's height: directions 0 to 3, and 4 to 7.
    float4 horizons_first;
    float4 horizons_last;
}

// The open part of a point: the part of the four texels around it, by their bilinear weights, that are not over it,
// and the baked horizons of those at its height. A texel is over the point from UnderBias to twice UnderBias, as in
// the cover test, so the two ways to see the sky blend over one texel at the edge of a cover, not at a stair of
// texels. A texel under the point by as much is another surface, such as the ground beside the top of a wall: its
// horizons look up at the wall, so they get no weight.
OpenPart get_open_part(SkyOcclusionConstants constants, float2 uv, float height)
{
    int last = int(constants.size) - 1;
    float2 at = uv * float(constants.size) - 0.5;
    int2 corner = int2(floor(at));
    float2 part = at - float2(corner);
    float bias = max(constants.under_bias, 1e-4);
    float covered = 0.0;
    float level = 0.0;
    OpenPart open;
    open.horizons_first = float4(0.0);
    open.horizons_last = float4(0.0);
    for (int i = 0; i < 4; i++)
    {
        int2 offset = int2(i & 1, i >> 1);
        uint2 texel = uint2(clamp(corner + offset, int2(0), int2(last)));
        float over = constants.raw_heights.Load(texel, 0u).r - height;
        float2 weights = lerp(1.0 - part, part, float2(offset));
        float weight = weights.x * weights.y;
        covered += weight * saturate(over / bias - 1.0);
        float at_level = weight * saturate(2.0 - abs(over) / bias);
        open.horizons_first += at_level * constants.horizons_first.Load(texel, 0u);
        open.horizons_last += at_level * constants.horizons_last.Load(texel, 0u);
        level += at_level;
    }

    // With no texel at the point's height, the horizon is flat.
    open.horizons_first /= max(level, 1e-4);
    open.horizons_last /= max(level, 1e-4);
    open.uncovered = 1.0 - covered;
    return open;
}

// The direction of the march at index, of HORIZON_DIRECTIONS.
float2 get_horizon_direction(uint index)
{
    float azimuth = 2.0 * PI * float(index) / float(HORIZON_DIRECTIONS);
    return float2(cos(azimuth), sin(azimuth));
}

// The metres from a point to the step of the march at index, from 1 to the count of steps: they grow with the square
// of the index.
float get_step_distance(SkyOcclusionConstants constants, uint index)
{
    float part = float(index) / float(max(constants.horizon_steps, 1u));
    return constants.horizon_reach * part * part;
}

// The horizon of a point at uv and height in the open, along the direction at index: the largest tangent of the
// elevation of a height along it, where 0 is the flat horizon. It is xarray-spatial's march. The gem bakes it for each
// texel at the texel's own height, as that source does for each cell.
public float get_open_horizon(SkyOcclusionConstants constants, float2 uv, float height, uint index)
{
    float2 direction = get_horizon_direction(index);
    // The linear filter makes a ramp of one texel at the edge of a roof. A point in the open beside the edge stands on
    // that ramp, so a step nearer than this gives it no horizon: it would read the ramp as a wall on every side.
    float least_distance = 1.5 / (float(constants.size) * constants.inverse_extent);
    float horizon = 0.0;
    for (uint r = 1u; r <= constants.horizon_steps; r++)
    {
        float distance = get_step_distance(constants, r);
        float2 at = uv + direction * distance * constants.inverse_extent;
        if (any(at < 0.0) || any(at > 1.0))
            break;

        if (distance >= least_distance)
            horizon = max(horizon, (sample_height(constants, at) - height) / distance);
    }

    return horizon;
}

// The part of its sky that a solid point sees, from 0 to 1, with XeGTAO's weight by the normal. A point that nothing
// covers takes the baked horizons of its texels. A point under a cover takes the cover as a thin sheet and marches to
// find its edge.
float get_sky_horizons(SkyOcclusionConstants constants, float3 world_position, float3 N, float2 uv)
{
    OpenPart open = get_open_part(constants, uv, world_position.y);
    float uncovered = open.uncovered;
    // A height more than this over the point covers it, as in the cover test.
    float cover_height = world_position.y + 2.0 * constants.under_bias;
    float seen_open = 0.0;
    float seen_covered = 0.0;
    float whole = 0.0;
    for (uint d = 0u; d < HORIZON_DIRECTIONS; d++)
    {
        float2 direction = get_horizon_direction(d);
        float horizon = d < 4u ? open.horizons_first[d] : open.horizons_last[d - 4u];
        // The largest tangent past the end of the cover, and the least tangent to the sheet of the cover.
        float far_horizon = 0.0;
        float sheet = 1e30;
        // A point in the open has no cover to find the edge of, so it does not march.
        bool is_under = uncovered < 1.0;
        // The last step under the cover, and the rise of the step before it. The last step can lie on the filter's
        // ramp at the cover's edge, so the sheet takes it only when the next step is under the cover too.
        float last_distance = 0.0;
        float last_rise = 0.0;
        float rise_before = 0.0;
        for (uint r = 1u; uncovered < 1.0 && r <= constants.horizon_steps; r++)
        {
            float distance = get_step_distance(constants, r);
            float2 at = uv + direction * distance * constants.inverse_extent;
            if (any(at < 0.0) || any(at > 1.0))
                break;

            float height = sample_height(constants, at);
            float rise = height - world_position.y;
            if (is_under && height > cover_height)
            {
                if (last_distance > 0.0)
                    sheet = min(sheet, last_rise / last_distance);
                rise_before = last_rise;
                last_distance = distance;
                last_rise = rise;
                continue;
            }

            if (is_under && last_distance > 0.0)
            {
                // The cover ended between the last step and this one: halve the gap to find its edge.
                float inside = last_distance;
                float outside = distance;
                for (uint i = 0u; i < COVER_EDGE_STEPS; i++)
                {
                    float middle = 0.5 * (inside + outside);
                    float2 middle_at = uv + direction * middle * constants.inverse_extent;
                    if (sample_height(constants, middle_at) > cover_height)
                        inside = middle;
                    else
                        outside = middle;
                }

                sheet = min(sheet, max(last_rise, rise_before) / inside);
            }

            is_under = false;

            far_horizon = max(far_horizon, rise / distance);
        }

        // The slice of the direction: the zenith is its axis, and the direction its positive side.
        float along = dot(N.xz, direction);
        float projected_length = length(float2(N.y, along));
        if (projected_length < 1e-4)
            continue;

        float n = atan2(along, N.y);
        float cos_n = cos(n);
        whole += projected_length * get_sky_arc(0.0, HALF_PI, n, cos_n);
        seen_open += projected_length * get_sky_arc(0.0, HALF_PI - atan(horizon), n, cos_n);
        // A cover that does not end within the reach hides the sky of the direction.
        if (!is_under && uncovered < 1.0)
            seen_covered += projected_length * get_sky_arc(HALF_PI - atan(max(sheet, 0.0)), HALF_PI - atan(far_horizon), n, cos_n);
    }

    // A surface that faces straight down has no sky to see.
    if (whole < 1e-4)
        return 0.0;

    return saturate(lerp(seen_covered, seen_open, uncovered) / whole);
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
    if (constants.is_horizon_on != 0u && !is_porous)
    {
        // The march starts at the point itself: the offsets along the normal are the talk's.
        float2 point_uv = (world_position.xz - constants.world_min) * constants.inverse_extent;
        if (any(point_uv < 0.0) || any(point_uv > 1.0))
            return 1.0;

        return get_sky_horizons(constants, world_position, N, point_uv);
    }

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
