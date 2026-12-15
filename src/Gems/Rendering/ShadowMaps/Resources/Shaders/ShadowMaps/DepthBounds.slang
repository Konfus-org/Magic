// The nearest and the farthest view depth of what a view's depth holds: the depth reduction of Sample Distribution
// Shadow Maps (Lauritzen, Salvi and Lefohn, I3D 2011), as MJP's Shadows sample does it in Shadows/DepthReduction.hlsl
// (github.com/TheRealMJP/Shadows, MIT, THIRD-PARTY-NOTICES.md): each sample's depth made linear, the samples at the far
// plane left out, and a tree reduction of the min and the max over each group in shared memory.
//
// Changes from the source:
// - One pass: each group's min and max go into the result with an atomic min and max, in place of the source's
//   passes over a smaller texture each time. Positive floats keep their order as unsigned integers.
// - Magic's depth is reversed and infinite: the view depth is near over the depth (ToViewZ of Core/Math.slang), and
//   the far plane, the sky, is 0.
// - The result is the view depth in metres, not the depth over the camera's range.
// - A thread reads each PIXEL_STEP-th pixel of the depth, in each direction. The bounds only place the cascades.
//   A surface one pixel thin that no sample reads, such as a twig before a far slope, can be outside the bounds.
module "ShadowMaps/DepthBounds";
import Core.Heap;
import Core.Math;
import Core.Pass;

// The twin of DepthPixelStep in Renderer.cs.
static const uint PIXEL_STEP = 2u;
static const uint GROUP = 16u;
static const uint THREADS = GROUP * GROUP;

groupshared float2 depth_samples[THREADS];

// The pass header: x the view's depth, y the result (the min and the max as two uints, which the pass before set to
// the largest uint and 0), z the camera's near plane in metres as a float's bits.
[shader("compute")]
[numthreads(16, 16, 1)]
public void ComputeDepthBounds(uint3 id : SV_DispatchThreadID, uint index : SV_GroupIndex)
{
    GpuConstants header = GetPassHeader();
    TextureRef depth = { header.x };
    BufferRef result = { header.y };
    float near = asfloat(header.z);
    uint2 size;
    depth.Get().GetDimensions(size.x, size.y);

    float2 bounds = float2(1e30, 0.0);
    uint2 pixel = id.xy * PIXEL_STEP;
    if (all(pixel < size))
    {
        float sample = depth.Load(pixel, 0u).r;
        // The far plane is left out, so that the sky does not set the bounds.
        if (sample > 0.0)
        {
            float view_z = ToViewZ(sample, near);
            bounds = float2(view_z, view_z);
        }
    }

    depth_samples[index] = bounds;
    GroupMemoryBarrierWithGroupSync();
    for (uint s = THREADS / 2u; s > 0u; s >>= 1u)
    {
        if (index < s)
        {
            float2 other = depth_samples[index + s];
            depth_samples[index] = float2(min(depth_samples[index].x, other.x), max(depth_samples[index].y, other.y));
        }

        GroupMemoryBarrierWithGroupSync();
    }

    if (index == 0u && depth_samples[0].y > 0.0)
    {
        result.InterlockedMin(0u, asuint(depth_samples[0].x));
        result.InterlockedMax(4u, asuint(depth_samples[0].y));
    }
}
