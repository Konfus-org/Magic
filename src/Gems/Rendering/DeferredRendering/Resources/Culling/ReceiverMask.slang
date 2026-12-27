// The receiver mask of each caster view: Shadow Caster Culling for Efficient Shadow Mapping (Bittner, Mattausch,
// Silvennoinen and Wimmer, I3D 2011), the fragment mask of section 4.4. A texel of a caster view's mask is set when a
// surface that the camera sees lies in it, so the culling keeps only the casters that can shadow a surface that the
// picture shows: a caster whose shadow falls on nothing visible draws in no map.
//
// Changes from the paper, which renders the receivers into the light view and tests each fragment against the camera's
// depth buffer, and culls with a stencil test while it draws:
// - The paper's "reversed" shadow test is made from the other side: each pixel of the camera's depth, a surface that
//   the camera sees, goes into the caster view and sets its texel. It sets the same texels as the paper's test, as both
//   mark the light-space places of the visible receiver fragments, with no pass over the world's geometry.
// - The mask is MASK_SIZE texels on a side for each caster view, and a pyramid of the max of each 2x2 texels over it,
//   which the culling reads as a hierarchical test of each caster's light-space bounding rectangle, as the paper's
//   occlusion queries test a node's bounding box against the mask.
// - The test is only of the light-space rectangle, as the paper's stencil mask: the depth of the receivers is not kept.
module "DeferredRendering/Culling/ReceiverMask";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import DeferredRendering.Culling.CullView;

// The texels along a side of a caster view's mask.
public static const uint MASK_SIZE = 32u;
public static const uint MASK_LEVELS = 6u;
// The texels of one caster view's mask with its pyramid: 32x32, 16x16, 8x8, 4x4, 2x2 and 1x1. The twin of
// ReceiverMaskTexels in Culling/Renderer.cs.
public static const uint MASK_TEXELS = 1365u;

// The first texel of each level of a caster view's mask.
public uint GetMaskLevelOffset(uint level)
{
    uint offset = 0u;
    for (uint i = 0u; i < level; i++)
    {
        uint side = MASK_SIZE >> i;
        offset += side * side;
    }
    return offset;
}

// The twin of ReceiverMaskConstants in ReceiverMaskConstants.cs, at the heap id of the pass header's x.
public struct ReceiverMaskConstants
{
    // The camera's GpuView row and depth.
    public ViewRef view;
    public TextureRef depth;
    // The world to clip matrix of each caster view.
    public ArrayRef<float4x4> clip_from_world;
    // The GPU views that were written in this frame, which replace the first views' matrices.
    public ArrayRef<GpuCullView> gpu_views;
    public uint gpu_view_count;
    // MASK_TEXELS uints for each caster view: non-zero where a visible surface is.
    public ArrayRef<uint> masks;
    public uint view_count;
    // The pixels of the camera's depth from one that is marked to the next, along each axis.
    public uint pixel_step;
}

// The world to clip matrix of a caster view.
public float4x4 GetLightClipFromWorld(
    ArrayRef<float4x4> clip_from_world, ArrayRef<GpuCullView> gpu_views, uint gpu_view_count, uint caster_view)
{
    return caster_view < gpu_view_count ? gpu_views[caster_view].clip_from_world : clip_from_world[caster_view];
}

// Each pixel_step-th pixel of the camera's depth with a surface sets its texel in the mask of each caster view that it
// lies in.
[shader("compute")]
[numthreads(8, 8, 1)]
public void MarkReceivers(uint3 id : SV_DispatchThreadID)
{
    ReceiverMaskConstants constants = LoadConstants<ReceiverMaskConstants>();
    uint2 size = constants.depth.GetSize(0u);
    uint2 pixel = id.xy * constants.pixel_step;
    if (any(pixel >= size))
        return;

    // The sky is no receiver.
    float depth = constants.depth.Load(pixel, 0u).r;
    if (depth <= 0.0)
        return;

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float2 uv = (float2(pixel) + 0.5) / float2(size);
    float3 world = view.position_ndc_to_world(float3(uv_to_ndc(uv), depth));
    for (uint caster_view = 0u; caster_view < constants.view_count; caster_view++)
    {
        float4x4 clip_from_world = GetLightClipFromWorld(
            constants.clip_from_world, constants.gpu_views, constants.gpu_view_count, caster_view);
        float4 clip = mul(float4(world, 1.0), clip_from_world);
        if (clip.w <= 0.0)
            continue;

        // As the shading's lookup: a point outside the view's volume takes no shadow from it.
        float3 ndc = clip.xyz / clip.w;
        if (any(abs(ndc.xy) > 1.0) || ndc.z < 0.0 || ndc.z > 1.0)
            continue;

        uint2 texel = min(uint2(ndc_to_uv(ndc.xy) * float(MASK_SIZE)), uint2(MASK_SIZE - 1u));
        constants.masks[caster_view * MASK_TEXELS + texel.y * MASK_SIZE + texel.x] = 1u;
    }
}

groupshared uint mask_texels[MASK_SIZE * MASK_SIZE];

// The pyramid of each caster view's mask, one group a view: each texel of a level is the max of its 2x2 below.
[shader("compute")]
[numthreads(32, 32, 1)]
public void ReduceReceivers(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID)
{
    ReceiverMaskConstants constants = LoadConstants<ReceiverMaskConstants>();
    uint first = group.x * MASK_TEXELS;
    uint index = lane.y * MASK_SIZE + lane.x;
    mask_texels[index] = constants.masks[first + index];
    GroupMemoryBarrierWithGroupSync();

    for (uint level = 1u; level < MASK_LEVELS; level++)
    {
        uint side = MASK_SIZE >> level;
        uint below = side * 2u;
        uint value = 0u;
        bool is_texel = lane.x < side && lane.y < side;
        if (is_texel)
        {
            uint2 corner = lane.xy * 2u;
            value = max(
                max(mask_texels[corner.y * below + corner.x], mask_texels[corner.y * below + corner.x + 1u]),
                max(
                    mask_texels[(corner.y + 1u) * below + corner.x],
                    mask_texels[(corner.y + 1u) * below + corner.x + 1u]));
        }

        GroupMemoryBarrierWithGroupSync();
        if (is_texel)
        {
            mask_texels[lane.y * side + lane.x] = value;
            constants.masks[first + GetMaskLevelOffset(level) + lane.y * side + lane.x] = value;
        }

        GroupMemoryBarrierWithGroupSync();
    }
}

// Whether a caster whose light-space rectangle runs from uv_min to uv_max can shadow a visible surface in the mask of
// caster_view: the rectangle, grown by a texel for the filter of the lookup and the bias, tested at the level where it
// spans at most two texels, as a hierarchical occlusion test.
public bool HasReceivers(ArrayRef<uint> masks, uint caster_view, float2 uv_min, float2 uv_max)
{
    int2 low = clamp(int2(floor(saturate(uv_min) * float(MASK_SIZE))) - 1, 0, int(MASK_SIZE) - 1);
    int2 high = clamp(int2(floor(saturate(uv_max) * float(MASK_SIZE))) + 1, 0, int(MASK_SIZE) - 1);
    uint span = uint(max(high.x - low.x, high.y - low.y)) + 1u;
    uint level = 0u;
    while ((span >> level) > 2u && level + 1u < MASK_LEVELS)
        level++;

    uint side = MASK_SIZE >> level;
    uint offset = caster_view * MASK_TEXELS + GetMaskLevelOffset(level);
    uint2 from = uint2(low) >> level;
    uint2 to = uint2(high) >> level;
    for (uint y = from.y; y <= to.y; y++)
    {
        for (uint x = from.x; x <= to.x; x++)
        {
            if (masks[offset + y * side + x] != 0u)
                return true;
        }
    }
    return false;
}
