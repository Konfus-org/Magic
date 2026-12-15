// XeGTAO: ground-truth ambient occlusion. A port of Source/Rendering/Shaders/XeGTAO.hlsli and XeGTAO.h of Intel's
// XeGTAO, version 1.30, commit a5b1686c, MIT (THIRD-PARTY-NOTICES.md). Copyright (C) 2016-2021, Intel Corporation.
// Implementation: Filip Strugar and Steve Mccalla. Details: https://github.com/GameTechDev/XeGTAO
//
// XeGTAO is based on GTAO/GTSO, Jimenez et al., "Practical Real-Time Strategies for Accurate Indirect Occlusion", 2016.
//
// The build of the source that this port keeps: XE_GTAO_FP32_DEPTHS, XE_GTAO_USE_HALF_FLOAT_PRECISION 0,
// XE_GTAO_USE_DEFAULT_CONSTANTS 0, XE_GTAO_COMPUTE_BENT_NORMALS, no XE_GTAO_GENERATE_NORMALS_INPLACE and no debug
// views. The code of the other builds is not here.
//
// Changes from the source:
// - Magic has no 16-bit types (SHADER_STANDARDS.md). So lpfloat is float, and the depths are 32-bit floats: the
//   source's own fp32 paths, XE_GTAO_FP32_DEPTHS and XE_GTAO_USE_HALF_FLOAT_PRECISION 0.
// - The resources are references to the heap (Core/Heap.slang): a Texture2D is a TextureRef, a SamplerState a
//   SamplerRef, and a RWTexture2D a StorageRef, one level of a texture.
// - The heap has storage images of floats only. So the working AO term and the output are R8G8B8A8_UNORM images
//   that hold the four channels of XeGTAO_EncodeVisibilityBentNormal (the bent normal * 0.5 + 0.5, and the
//   visibility), where the source packs them with XeGTAO_FLOAT4_to_R8G8B8A8_UNORM into one R32_UINT. A write to
//   UNORM rounds each channel to the same 8 bits, and a read gives the same value divided by 255, so the passes
//   compute the same numbers. The denoise gathers each channel on its own, where the source gathers the packed word.
// - GTAOConstants keeps only the members that the shaders read: ViewportSize, CameraTanHalfFOV, Padding0 and
//   ThinOccluderCompensation are not in it. Its layout is scalar, so it needs no padding.
// - XeGTAO_PrefilterDepths16x16 loads each second pixel of the source depth, where the source gathers 2x2 pixels:
//   the passes run at half the size of the depth, and a pixel of a pass is the pixel of the depth at 2 times its
//   place.
// - XE_GTAO_USE_DEFAULT_CONSTANTS is 0: the heuristics come from the constants, so one shader serves all settings.
//   With the default settings, it computes the same numbers as the shader that the source builds for them. The thin
//   occluder compensation alone is the source's default, XE_GTAO_DEFAULT_THIN_OCCLUDER_COMPENSATION: Magic sets no
//   other value.
// - Magic's depth is reversed with no far plane, so XeGTAO_ScreenSpaceToViewSpaceDepth is near / depth. The sky, at
//   depth 0, would divide to -infinity. It is infinitely far, so it gets the largest float, which
//   XeGTAO_ClampDepth then limits.
// - XeGTAO_ClampDepth limits a depth to 65504 also in this fp32 build, as the source does: its #ifdef of
//   XE_GTAO_USE_HALF_FLOAT_PRECISION is true for 0 too.
// - Literal swizzles (0.5.xx) are vector constructors, and integer vectors become float vectors with casts.
module "AmbientOcclusion/XeGTAO";
import Core.Heap;

public typedef float lpfloat;
public typedef float2 lpfloat2;
public typedef float3 lpfloat3;
public typedef float4 lpfloat4;
public typedef float3x3 lpfloat3x3;

static const float XE_GTAO_PI = 3.1415926535897932384626433832795;
static const float XE_GTAO_PI_HALF = 1.5707963267948966192313216916398;

// Global consts that need to be visible from both shader and cpp side
public static const uint XE_GTAO_DEPTH_MIP_LEVELS = 5; // this one is hard-coded to 5 for now

// for packing in UNORM (because raw, pre-denoised occlusion term can overshoot 1 but will later average out to 1)
static const float XE_GTAO_OCCLUSION_TERM_SCALE = 1.5;

// Magic: the strength of the thickness heuristic of the main pass, XeGTAO's default. GTAOConstants does not hold it.
static const float XE_GTAO_DEFAULT_THIN_OCCLUDER_COMPENSATION = 0.0;

// The twin of GTAOConstants in Constants.cs, which Renderer.cs fills as XeGTAO::GTAOUpdateConstants does.
public struct GTAOConstants
{
    public float2 ViewportPixelSize; // .zw == 1.0 / ViewportSize.xy

    public float2 DepthUnpackConsts;

    public float2 NDCToViewMul;
    public float2 NDCToViewAdd;

    public float2 NDCToViewMul_x_PixelSize;
    public float EffectRadius; // world (viewspace) maximum size of the shadow
    public float EffectFalloffRange;

    public float RadiusMultiplier;
    public float FinalValuePower;
    public float DenoiseBlurBeta;

    public float SampleDistributionPower;
    public float DepthMIPSamplingOffset;
    public int NoiseIndex; // frameIndex % 64 if using TAA or 0 otherwise
}

// From https://www.shadertoy.com/view/3tB3z3 - except we're using R2 here
static const uint XE_HILBERT_LEVEL = 6U;
static const uint XE_HILBERT_WIDTH = (1U << XE_HILBERT_LEVEL);
public uint HilbertIndex(uint posX, uint posY)
{
    uint index = 0U;
    for (uint curLevel = XE_HILBERT_WIDTH / 2U; curLevel > 0U; curLevel /= 2U)
    {
        uint regionX = (posX & curLevel) > 0U ? 1U : 0U;
        uint regionY = (posY & curLevel) > 0U ? 1U : 0U;
        index += curLevel * curLevel * ((3U * regionX) ^ regionY);
        if (regionY == 0U)
        {
            if (regionX == 1U)
            {
                posX = uint((XE_HILBERT_WIDTH - 1U)) - posX;
                posY = uint((XE_HILBERT_WIDTH - 1U)) - posY;
            }

            uint temp = posX;
            posX = posY;
            posY = temp;
        }
    }
    return index;
}

// Inputs are screen XY and viewspace depth, output is viewspace position
float3 XeGTAO_ComputeViewspacePosition(const float2 screenPos, const float viewspaceDepth, const GTAOConstants consts)
{
    float3 ret;
    ret.xy = (consts.NDCToViewMul * screenPos.xy + consts.NDCToViewAdd) * viewspaceDepth;
    ret.z = viewspaceDepth;
    return ret;
}

float XeGTAO_ScreenSpaceToViewSpaceDepth(const float screenDepth, const GTAOConstants consts)
{
    float depthLinearizeMul = consts.DepthUnpackConsts.x;
    float depthLinearizeAdd = consts.DepthUnpackConsts.y;
    // Magic: the sky, at depth 0, is infinitely far.
    if (screenDepth <= 0.0)
        return 3.402823466e+38;
    // Optimised version of "-cameraClipNear / (cameraClipFar - projDepth * (cameraClipFar - cameraClipNear)) * cameraClipFar"
    return depthLinearizeMul / (depthLinearizeAdd - screenDepth);
}

lpfloat4 XeGTAO_CalculateEdges(const lpfloat centerZ, const lpfloat leftZ, const lpfloat rightZ, const lpfloat topZ, const lpfloat bottomZ)
{
    lpfloat4 edgesLRTB = lpfloat4(leftZ, rightZ, topZ, bottomZ) - (lpfloat)centerZ;

    lpfloat slopeLR = (edgesLRTB.y - edgesLRTB.x) * 0.5;
    lpfloat slopeTB = (edgesLRTB.w - edgesLRTB.z) * 0.5;
    lpfloat4 edgesLRTBSlopeAdjusted = edgesLRTB + lpfloat4(slopeLR, -slopeLR, slopeTB, -slopeTB);
    edgesLRTB = min(abs(edgesLRTB), abs(edgesLRTBSlopeAdjusted));
    return lpfloat4(saturate((1.25 - edgesLRTB / (centerZ * 0.011))));
}

// packing/unpacking for edges; 2 bits per edge mean 4 gradient values (0, 0.33, 0.66, 1) for smoother transitions!
lpfloat XeGTAO_PackEdges(lpfloat4 edgesLRTB)
{
    // integer version:
    // edgesLRTB = saturate(edgesLRTB) * 2.9.xxxx + 0.5.xxxx;
    // return (((uint)edgesLRTB.x) << 6) + (((uint)edgesLRTB.y) << 4) + (((uint)edgesLRTB.z) << 2) + (((uint)edgesLRTB.w));
    //
    // optimized, should be same as above
    edgesLRTB = round(saturate(edgesLRTB) * 2.9);
    return dot(edgesLRTB, lpfloat4(64.0 / 255.0, 16.0 / 255.0, 4.0 / 255.0, 1.0 / 255.0));
}

// http://h14s.p5r.org/2012/09/0x5f3759df.html, [Drobot2014a] Low Level Optimizations for GCN, https://blog.selfshadow.com/publications/s2016-shading-course/activision/s2016_pbs_activision_occlusion.pdf slide 63
lpfloat XeGTAO_FastSqrt(float x)
{
    return (lpfloat)(asfloat(0x1fbd1df5 + (asint(x) >> 1)));
}
// input [-1, 1] and output [0, PI], from https://seblagarde.wordpress.com/2014/12/01/inverse-trigonometric-functions-gpu-optimization-for-amd-gcn-architecture/
lpfloat XeGTAO_FastACos(lpfloat inX)
{
    const lpfloat PI = 3.141593;
    const lpfloat HALF_PI = 1.570796;
    lpfloat x = abs(inX);
    lpfloat res = -0.156583 * x + HALF_PI;
    res *= XeGTAO_FastSqrt(1.0 - x);
    return (inX >= 0) ? res : PI - res;
}

lpfloat4 XeGTAO_EncodeVisibilityBentNormal(lpfloat visibility, lpfloat3 bentNormal)
{
    // Magic: the UNORM target rounds each channel to 8 bits, as XeGTAO_FLOAT4_to_R8G8B8A8_UNORM does.
    return lpfloat4(bentNormal * 0.5 + 0.5, visibility);
}

void XeGTAO_OutputWorkingTerm(const uint2 pixCoord, lpfloat visibility, lpfloat3 bentNormal, StorageRef outWorkingAOTerm)
{
    visibility = saturate(visibility / lpfloat(XE_GTAO_OCCLUSION_TERM_SCALE));
    outWorkingAOTerm.Store(pixCoord, XeGTAO_EncodeVisibilityBentNormal(visibility, bentNormal));
}

// "Efficiently building a matrix to rotate one vector to another"
// http://cs.brown.edu/research/pubs/pdfs/1999/Moller-1999-EBA.pdf / https://dl.acm.org/doi/10.1080/10867651.1999.10487509
// (using https://github.com/assimp/assimp/blob/master/include/assimp/matrix3x3.inl#L275 as a code reference as it seems to be best)
lpfloat3x3 XeGTAO_RotFromToMatrix(lpfloat3 from, lpfloat3 to)
{
    const lpfloat e = dot(from, to);
    const lpfloat f = abs(e); //(e < 0)? -e:e;

    // WARNING: This has not been tested/worked through, especially not for 16bit floats; seems to work in our special use case (from is always {0, 0, -1}) but wouldn't use it in general
    if (f > lpfloat(1.0 - 0.0003))
        return lpfloat3x3(1, 0, 0, 0, 1, 0, 0, 0, 1);

    const lpfloat3 v = cross(from, to);
    /* ... use this hand optimized version (9 mults less) */
    const lpfloat h = (1.0) / (1.0 + e); /* optimization by Gottfried Chen */
    const lpfloat hvx = h * v.x;
    const lpfloat hvz = h * v.z;
    const lpfloat hvxy = hvx * v.y;
    const lpfloat hvxz = hvx * v.z;
    const lpfloat hvyz = hvz * v.y;

    lpfloat3x3 mtx;
    mtx[0][0] = e + hvx * v.x;
    mtx[0][1] = hvxy - v.z;
    mtx[0][2] = hvxz + v.y;

    mtx[1][0] = hvxy + v.z;
    mtx[1][1] = e + h * v.y * v.y;
    mtx[1][2] = hvyz - v.x;

    mtx[2][0] = hvxz - v.y;
    mtx[2][1] = hvyz + v.x;
    mtx[2][2] = e + hvz * v.z;

    return mtx;
}

public void XeGTAO_MainPass(const uint2 pixCoord, lpfloat sliceCount, lpfloat stepsPerSlice, const lpfloat2 localNoise, lpfloat3 viewspaceNormal, const GTAOConstants consts,
    TextureRef sourceViewspaceDepth, SamplerRef depthSampler, StorageRef outWorkingAOTerm, StorageRef outWorkingEdges)
{
    float2 normalizedScreenPos = (float2(pixCoord) + float2(0.5)) * consts.ViewportPixelSize;

    lpfloat4 valuesUL = sourceViewspaceDepth.Get().GatherRed(depthSampler.Get(), float2(float2(pixCoord) * consts.ViewportPixelSize));
    lpfloat4 valuesBR = sourceViewspaceDepth.Get().GatherRed(depthSampler.Get(), float2(float2(pixCoord) * consts.ViewportPixelSize), int2(1, 1));

    // viewspace Z at the center
    lpfloat viewspaceZ = valuesUL.y; //sourceViewspaceDepth.SampleLevel( depthSampler, normalizedScreenPos, 0 ).x;

    // viewspace Zs left top right bottom
    const lpfloat pixLZ = valuesUL.x;
    const lpfloat pixTZ = valuesUL.z;
    const lpfloat pixRZ = valuesBR.z;
    const lpfloat pixBZ = valuesBR.x;

    lpfloat4 edgesLRTB = XeGTAO_CalculateEdges((lpfloat)viewspaceZ, (lpfloat)pixLZ, (lpfloat)pixRZ, (lpfloat)pixTZ, (lpfloat)pixBZ);
    outWorkingEdges.Store(pixCoord, float4(XeGTAO_PackEdges(edgesLRTB)));

    // Move center pixel slightly towards camera to avoid imprecision artifacts due to depth buffer imprecision; offset depends on depth texture format used
    viewspaceZ *= 0.99999; // this is good for FP32 depth buffer

    const float3 pixCenterPos = XeGTAO_ComputeViewspacePosition(normalizedScreenPos, viewspaceZ, consts);
    const lpfloat3 viewVec = (lpfloat3)normalize(-pixCenterPos);

    // prevents normals that are facing away from the view vector - xeGTAO struggles with extreme cases, but in Vanilla it seems rare so it's disabled by default
    // viewspaceNormal = normalize( viewspaceNormal + max( 0, -dot( viewspaceNormal, viewVec ) ) * viewVec );

    const lpfloat effectRadius = (lpfloat)consts.EffectRadius * (lpfloat)consts.RadiusMultiplier;
    const lpfloat sampleDistributionPower = (lpfloat)consts.SampleDistributionPower;
    const lpfloat thinOccluderCompensation = (lpfloat)XE_GTAO_DEFAULT_THIN_OCCLUDER_COMPENSATION;
    const lpfloat falloffRange = (lpfloat)consts.EffectFalloffRange * effectRadius;

    const lpfloat falloffFrom = effectRadius * ((lpfloat)1 - (lpfloat)consts.EffectFalloffRange);

    // fadeout precompute optimisation
    const lpfloat falloffMul = (lpfloat)-1.0 / (falloffRange);
    const lpfloat falloffAdd = falloffFrom / (falloffRange) + (lpfloat)1.0;

    lpfloat visibility = 0;
    lpfloat3 bentNormal = 0;

    // see "Algorithm 1" in https://www.activision.com/cdn/research/Practical_Real_Time_Strategies_for_Accurate_Indirect_Occlusion_NEW%20VERSION_COLOR.pdf
    {
        const lpfloat noiseSlice = (lpfloat)localNoise.x;
        const lpfloat noiseSample = (lpfloat)localNoise.y;

        // quality settings / tweaks / hacks
        const lpfloat pixelTooCloseThreshold = 1.3; // if the offset is under approx pixel size (pixelTooCloseThreshold), push it out to the minimum distance

        // approx viewspace pixel size at pixCoord; approximation of NDCToViewspace( normalizedScreenPos.xy + consts.ViewportPixelSize.xy, pixCenterPos.z ).xy - pixCenterPos.xy;
        const float2 pixelDirRBViewspaceSizeAtCenterZ = float2(viewspaceZ) * consts.NDCToViewMul_x_PixelSize;

        lpfloat screenspaceRadius = effectRadius / (lpfloat)pixelDirRBViewspaceSizeAtCenterZ.x;

        // fade out for small screen radii
        visibility += saturate((10 - screenspaceRadius) / 100) * 0.5;

        // this is the min distance to start sampling from to avoid sampling from the center pixel (no useful data obtained from sampling center pixel)
        const lpfloat minS = (lpfloat)pixelTooCloseThreshold / screenspaceRadius;

        //[unroll]
        for (lpfloat slice = 0; slice < sliceCount; slice++)
        {
            lpfloat sliceK = (slice + noiseSlice) / sliceCount;
            // lines 5, 6 from the paper
            lpfloat phi = sliceK * XE_GTAO_PI;
            lpfloat cosPhi = cos(phi);
            lpfloat sinPhi = sin(phi);
            lpfloat2 omega = lpfloat2(cosPhi, -sinPhi); //lpfloat2 on omega causes issues with big radii

            // convert to screen units (pixels) for later use
            omega *= screenspaceRadius;

            // line 8 from the paper
            const lpfloat3 directionVec = lpfloat3(cosPhi, sinPhi, 0);

            // line 9 from the paper
            const lpfloat3 orthoDirectionVec = directionVec - (dot(directionVec, viewVec) * viewVec);

            // line 10 from the paper
            //axisVec is orthogonal to directionVec and viewVec, used to define projectedNormal
            const lpfloat3 axisVec = normalize(cross(orthoDirectionVec, viewVec));

            // alternative line 9 from the paper
            // float3 orthoDirectionVec = cross( viewVec, axisVec );

            // line 11 from the paper
            lpfloat3 projectedNormalVec = viewspaceNormal - axisVec * dot(viewspaceNormal, axisVec);

            // line 13 from the paper
            lpfloat signNorm = (lpfloat)sign(dot(orthoDirectionVec, projectedNormalVec));

            // line 14 from the paper
            lpfloat projectedNormalVecLength = length(projectedNormalVec);
            lpfloat cosNorm = (lpfloat)saturate(dot(projectedNormalVec, viewVec) / projectedNormalVecLength);

            // line 15 from the paper
            lpfloat n = signNorm * XeGTAO_FastACos(cosNorm);

            // this is a lower weight target; not using -1 as in the original paper because it is under horizon, so a 'weight' has different meaning based on the normal
            const lpfloat lowHorizonCos0 = cos(n + XE_GTAO_PI_HALF);
            const lpfloat lowHorizonCos1 = cos(n - XE_GTAO_PI_HALF);

            // lines 17, 18 from the paper, manually unrolled the 'side' loop
            lpfloat horizonCos0 = lowHorizonCos0; //-1;
            lpfloat horizonCos1 = lowHorizonCos1; //-1;

            [unroll]
            for (lpfloat step = 0; step < stepsPerSlice; step++)
            {
                // R1 sequence (http://extremelearning.com.au/unreasonable-effectiveness-of-quasirandom-sequences/)
                const lpfloat stepBaseNoise = lpfloat(slice + step * stepsPerSlice) * 0.6180339887498948482; // <- this should unroll
                lpfloat stepNoise = frac(noiseSample + stepBaseNoise);

                // approx line 20 from the paper, with added noise
                lpfloat s = (step + stepNoise) / (stepsPerSlice); // + (lpfloat2)1e-6f);

                // additional distribution modifier
                s = (lpfloat)pow(s, (lpfloat)sampleDistributionPower);

                // avoid sampling center pixel
                s += minS;

                // approx lines 21-22 from the paper, unrolled
                lpfloat2 sampleOffset = s * omega;

                lpfloat sampleOffsetLength = length(sampleOffset);

                // note: when sampling, using point_point_point or point_point_linear sampler works, but linear_linear_linear will cause unwanted interpolation between neighbouring depth values on the same MIP level!
                const lpfloat mipLevel = (lpfloat)clamp(log2(sampleOffsetLength) - consts.DepthMIPSamplingOffset, 0, XE_GTAO_DEPTH_MIP_LEVELS);

                // Snap to pixel center (more correct direction math, avoids artifacts due to sampling pos not matching depth texel center - messes up slope - but adds other
                // artifacts due to them being pushed off the slice). Also use full precision for high res cases.
                sampleOffset = round(sampleOffset) * (lpfloat2)consts.ViewportPixelSize;

                float2 sampleScreenPos0 = normalizedScreenPos + sampleOffset;
                float SZ0 = sourceViewspaceDepth.SampleLevel(depthSampler, sampleScreenPos0, mipLevel).x;
                float3 samplePos0 = XeGTAO_ComputeViewspacePosition(sampleScreenPos0, SZ0, consts);

                float2 sampleScreenPos1 = normalizedScreenPos - sampleOffset;
                float SZ1 = sourceViewspaceDepth.SampleLevel(depthSampler, sampleScreenPos1, mipLevel).x;
                float3 samplePos1 = XeGTAO_ComputeViewspacePosition(sampleScreenPos1, SZ1, consts);

                float3 sampleDelta0 = (samplePos0 - float3(pixCenterPos)); // using lpfloat for sampleDelta causes precision issues
                float3 sampleDelta1 = (samplePos1 - float3(pixCenterPos)); // using lpfloat for sampleDelta causes precision issues
                lpfloat sampleDist0 = (lpfloat)length(sampleDelta0);
                lpfloat sampleDist1 = (lpfloat)length(sampleDelta1);

                // approx lines 23, 24 from the paper, unrolled
                lpfloat3 sampleHorizonVec0 = (lpfloat3)(sampleDelta0 / sampleDist0);
                lpfloat3 sampleHorizonVec1 = (lpfloat3)(sampleDelta1 / sampleDist1);

                // any sample out of radius should be discarded - also use fallof range for smooth transitions; this is a modified idea from "4.3 Implementation details, Bounding the sampling area"
                // this is our own thickness heuristic that relies on sooner discarding samples behind the center
                lpfloat falloffBase0 = length(lpfloat3(sampleDelta0.x, sampleDelta0.y, sampleDelta0.z * (1 + thinOccluderCompensation)));
                lpfloat falloffBase1 = length(lpfloat3(sampleDelta1.x, sampleDelta1.y, sampleDelta1.z * (1 + thinOccluderCompensation)));
                lpfloat weight0 = saturate(falloffBase0 * falloffMul + falloffAdd);
                lpfloat weight1 = saturate(falloffBase1 * falloffMul + falloffAdd);

                // sample horizon cos
                lpfloat shc0 = (lpfloat)dot(sampleHorizonVec0, viewVec);
                lpfloat shc1 = (lpfloat)dot(sampleHorizonVec1, viewVec);

                // discard unwanted samples
                shc0 = lerp(lowHorizonCos0, shc0, weight0); // this would be more correct but too expensive: cos(lerp( acos(lowHorizonCos0), acos(shc0), weight0 ));
                shc1 = lerp(lowHorizonCos1, shc1, weight1); // this would be more correct but too expensive: cos(lerp( acos(lowHorizonCos1), acos(shc1), weight1 ));

                // thickness heuristic - see "4.3 Implementation details, Height-field assumption considerations"
                // this is a version where thicknessHeuristic is completely disabled
                horizonCos0 = max(horizonCos0, shc0);
                horizonCos1 = max(horizonCos1, shc1);
            }

            // I can't figure out the slight overdarkening on high slopes, so I'm adding this fudge - in the training set, 0.05 is close (PSNR 21.34) to disabled (PSNR 21.45)
            projectedNormalVecLength = lerp(projectedNormalVecLength, 1, 0.05);

            // line ~27, unrolled
            lpfloat h0 = -XeGTAO_FastACos((lpfloat)horizonCos1);
            lpfloat h1 = XeGTAO_FastACos((lpfloat)horizonCos0);
            lpfloat iarc0 = ((lpfloat)cosNorm + (lpfloat)2 * (lpfloat)h0 * (lpfloat)sin(n) - (lpfloat)cos((lpfloat)2 * (lpfloat)h0 - n)) / (lpfloat)4;
            lpfloat iarc1 = ((lpfloat)cosNorm + (lpfloat)2 * (lpfloat)h1 * (lpfloat)sin(n) - (lpfloat)cos((lpfloat)2 * (lpfloat)h1 - n)) / (lpfloat)4;
            lpfloat localVisibility = (lpfloat)projectedNormalVecLength * (lpfloat)(iarc0 + iarc1);
            visibility += localVisibility;

            // see "Algorithm 2 Extension that computes bent normals b."
            lpfloat t0 = (6 * sin(h0 - n) - sin(3 * h0 - n) + 6 * sin(h1 - n) - sin(3 * h1 - n) + 16 * sin(n) - 3 * (sin(h0 + n) + sin(h1 + n))) / 12;
            lpfloat t1 = (-cos(3 * h0 - n) - cos(3 * h1 - n) + 8 * cos(n) - 3 * (cos(h0 + n) + cos(h1 + n))) / 12;
            lpfloat3 localBentNormal = lpfloat3(directionVec.x * (lpfloat)t0, directionVec.y * (lpfloat)t0, -lpfloat(t1));
            localBentNormal = (lpfloat3)mul(XeGTAO_RotFromToMatrix(lpfloat3(0, 0, -1), viewVec), localBentNormal) * projectedNormalVecLength;
            bentNormal += localBentNormal;
        }
        visibility /= (lpfloat)sliceCount;
        visibility = pow(visibility, (lpfloat)consts.FinalValuePower);
        visibility = max((lpfloat)0.03, visibility); // disallow total occlusion (which wouldn't make any sense anyhow since pixel is visible but also helps with packing bent normals)

        bentNormal = normalize(bentNormal);
    }

    XeGTAO_OutputWorkingTerm(pixCoord, visibility, bentNormal, outWorkingAOTerm);
}

// weighted average depth filter
lpfloat XeGTAO_DepthMIPFilter(lpfloat depth0, lpfloat depth1, lpfloat depth2, lpfloat depth3, const GTAOConstants consts)
{
    lpfloat maxDepth = max(max(depth0, depth1), max(depth2, depth3));

    const lpfloat depthRangeScaleFactor = 0.75; // found empirically :)
    const lpfloat effectRadius = depthRangeScaleFactor * (lpfloat)consts.EffectRadius * (lpfloat)consts.RadiusMultiplier;
    const lpfloat falloffRange = (lpfloat)consts.EffectFalloffRange * effectRadius;
    const lpfloat falloffFrom = effectRadius * ((lpfloat)1 - (lpfloat)consts.EffectFalloffRange);
    // fadeout precompute optimisation
    const lpfloat falloffMul = (lpfloat)-1.0 / (falloffRange);
    const lpfloat falloffAdd = falloffFrom / (falloffRange) + (lpfloat)1.0;

    lpfloat weight0 = saturate((maxDepth - depth0) * falloffMul + falloffAdd);
    lpfloat weight1 = saturate((maxDepth - depth1) * falloffMul + falloffAdd);
    lpfloat weight2 = saturate((maxDepth - depth2) * falloffMul + falloffAdd);
    lpfloat weight3 = saturate((maxDepth - depth3) * falloffMul + falloffAdd);

    lpfloat weightSum = weight0 + weight1 + weight2 + weight3;
    return (weight0 * depth0 + weight1 * depth1 + weight2 * depth2 + weight3 * depth3) / weightSum;
}

// This is also a good place to do non-linear depth conversion for cases where one wants the 'radius' (effectively the threshold between near-field and far-field GI),
// is required to be non-linear (i.e. very large outdoors environments).
lpfloat XeGTAO_ClampDepth(float depth)
{
    return (lpfloat)clamp(depth, 0.0, 65504.0);
}

groupshared lpfloat g_scratchDepths[8][8];
public void XeGTAO_PrefilterDepths16x16(uint2 dispatchThreadID /*: SV_DispatchThreadID*/, uint2 groupThreadID /*: SV_GroupThreadID*/, const GTAOConstants consts, TextureRef sourceNDCDepth, SamplerRef depthSampler, StorageRef outDepth0, StorageRef outDepth1, StorageRef outDepth2, StorageRef outDepth3, StorageRef outDepth4)
{
    // MIP 0
    const uint2 baseCoord = dispatchThreadID;
    const uint2 pixCoord = baseCoord * 2;
    float4 depths4 = float4(
        sourceNDCDepth.Load(int2(pixCoord + uint2(0, 1)) * 2, 0).x,
        sourceNDCDepth.Load(int2(pixCoord + uint2(1, 1)) * 2, 0).x,
        sourceNDCDepth.Load(int2(pixCoord + uint2(1, 0)) * 2, 0).x,
        sourceNDCDepth.Load(int2(pixCoord + uint2(0, 0)) * 2, 0).x);
    lpfloat depth0 = XeGTAO_ClampDepth(XeGTAO_ScreenSpaceToViewSpaceDepth(depths4.w, consts));
    lpfloat depth1 = XeGTAO_ClampDepth(XeGTAO_ScreenSpaceToViewSpaceDepth(depths4.z, consts));
    lpfloat depth2 = XeGTAO_ClampDepth(XeGTAO_ScreenSpaceToViewSpaceDepth(depths4.x, consts));
    lpfloat depth3 = XeGTAO_ClampDepth(XeGTAO_ScreenSpaceToViewSpaceDepth(depths4.y, consts));
    outDepth0.Store(pixCoord + uint2(0, 0), float4((lpfloat)depth0));
    outDepth0.Store(pixCoord + uint2(1, 0), float4((lpfloat)depth1));
    outDepth0.Store(pixCoord + uint2(0, 1), float4((lpfloat)depth2));
    outDepth0.Store(pixCoord + uint2(1, 1), float4((lpfloat)depth3));

    // MIP 1
    lpfloat dm1 = XeGTAO_DepthMIPFilter(depth0, depth1, depth2, depth3, consts);
    outDepth1.Store(baseCoord, float4((lpfloat)dm1));
    g_scratchDepths[groupThreadID.x][groupThreadID.y] = dm1;

    GroupMemoryBarrierWithGroupSync();

    // MIP 2
    [branch]
    if (all((groupThreadID.xy % uint2(2)) == 0))
    {
        lpfloat inTL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 0];
        lpfloat inTR = g_scratchDepths[groupThreadID.x + 1][groupThreadID.y + 0];
        lpfloat inBL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 1];
        lpfloat inBR = g_scratchDepths[groupThreadID.x + 1][groupThreadID.y + 1];

        lpfloat dm2 = XeGTAO_DepthMIPFilter(inTL, inTR, inBL, inBR, consts);
        outDepth2.Store(baseCoord / 2, float4((lpfloat)dm2));
        g_scratchDepths[groupThreadID.x][groupThreadID.y] = dm2;
    }

    GroupMemoryBarrierWithGroupSync();

    // MIP 3
    [branch]
    if (all((groupThreadID.xy % uint2(4)) == 0))
    {
        lpfloat inTL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 0];
        lpfloat inTR = g_scratchDepths[groupThreadID.x + 2][groupThreadID.y + 0];
        lpfloat inBL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 2];
        lpfloat inBR = g_scratchDepths[groupThreadID.x + 2][groupThreadID.y + 2];

        lpfloat dm3 = XeGTAO_DepthMIPFilter(inTL, inTR, inBL, inBR, consts);
        outDepth3.Store(baseCoord / 4, float4((lpfloat)dm3));
        g_scratchDepths[groupThreadID.x][groupThreadID.y] = dm3;
    }

    GroupMemoryBarrierWithGroupSync();

    // MIP 4
    [branch]
    if (all((groupThreadID.xy % uint2(8)) == 0))
    {
        lpfloat inTL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 0];
        lpfloat inTR = g_scratchDepths[groupThreadID.x + 4][groupThreadID.y + 0];
        lpfloat inBL = g_scratchDepths[groupThreadID.x + 0][groupThreadID.y + 4];
        lpfloat inBR = g_scratchDepths[groupThreadID.x + 4][groupThreadID.y + 4];

        lpfloat dm4 = XeGTAO_DepthMIPFilter(inTL, inTR, inBL, inBR, consts);
        outDepth4.Store(baseCoord / 8, float4((lpfloat)dm4));
        //g_scratchDepths[ groupThreadID.x ][ groupThreadID.y ] = dm4;
    }
}

lpfloat4 XeGTAO_UnpackEdges(lpfloat _packedVal)
{
    uint packedVal = (uint)(_packedVal * 255.5);
    lpfloat4 edgesLRTB;
    edgesLRTB.x = lpfloat((packedVal >> 6) & 0x03) / 3.0; // there's really no need for mask (as it's an 8 bit input) but I'll leave it in so it doesn't cause any trouble in the future
    edgesLRTB.y = lpfloat((packedVal >> 4) & 0x03) / 3.0;
    edgesLRTB.z = lpfloat((packedVal >> 2) & 0x03) / 3.0;
    edgesLRTB.w = lpfloat((packedVal >> 0) & 0x03) / 3.0;

    return saturate(edgesLRTB);
}

typedef lpfloat4 AOTermType; // .xyz is bent normal, .w is visibility term

void XeGTAO_AddSample(AOTermType ssaoValue, lpfloat edgeValue, inout AOTermType sum, inout lpfloat sumWeight)
{
    lpfloat weight = edgeValue;

    sum += (weight * ssaoValue);
    sumWeight += weight;
}

void XeGTAO_Output(uint2 pixCoord, StorageRef outputTexture, AOTermType outputValue, const bool finalApply)
{
    lpfloat visibility = outputValue.w * ((finalApply) ? ((lpfloat)XE_GTAO_OCCLUSION_TERM_SCALE) : (1));
    lpfloat3 bentNormal = normalize(outputValue.xyz);
    outputTexture.Store(pixCoord.xy, XeGTAO_EncodeVisibilityBentNormal(visibility, bentNormal));
}

// Magic: the four channels come from four gathers, which the source packs into one word, and the UNORM texture
// already divides each by 255. XeGTAO_DecodeVisibilityBentNormal does not normalize the bent normal: it is done at
// the final step only.
void XeGTAO_DecodeGatherPartial(const float4 x, const float4 y, const float4 z, const float4 w, out AOTermType outDecoded[4])
{
    for (int i = 0; i < 4; i++)
        outDecoded[i] = lpfloat4(lpfloat3(x[i], y[i], z[i]) * 2.0 - 1.0, w[i]);
}

void XeGTAO_GatherPartial(Texture2D<float4> visibility, SamplerState pointSampler, float2 gatherCenter, int2 offset, out AOTermType outDecoded[4])
{
    XeGTAO_DecodeGatherPartial(
        visibility.GatherRed(pointSampler, gatherCenter, offset),
        visibility.GatherGreen(pointSampler, gatherCenter, offset),
        visibility.GatherBlue(pointSampler, gatherCenter, offset),
        visibility.GatherAlpha(pointSampler, gatherCenter, offset),
        outDecoded);
}

public void XeGTAO_Denoise(const uint2 pixCoordBase, const GTAOConstants consts, TextureRef sourceAOTerm, TextureRef sourceEdges, SamplerRef texSampler, StorageRef outputTexture, const bool finalApply)
{
    const lpfloat blurAmount = (finalApply) ? ((lpfloat)consts.DenoiseBlurBeta) : ((lpfloat)consts.DenoiseBlurBeta / (lpfloat)5.0);
    const lpfloat diagWeight = 0.85 * 0.5;

    AOTermType aoTerm[2]; // pixel pixCoordBase and pixel pixCoordBase + int2( 1, 0 )
    lpfloat4 edgesC_LRTB[2];
    lpfloat weightTL[2];
    lpfloat weightTR[2];
    lpfloat weightBL[2];
    lpfloat weightBR[2];

    // gather edge and visibility quads, used later
    const float2 gatherCenter = float2(pixCoordBase.x, pixCoordBase.y) * consts.ViewportPixelSize;
    Texture2D<float4> edges = sourceEdges.Get();
    Texture2D<float4> visibility = sourceAOTerm.Get();
    SamplerState pointSampler = texSampler.Get();
    lpfloat4 edgesQ0 = edges.GatherRed(pointSampler, gatherCenter, int2(0, 0));
    lpfloat4 edgesQ1 = edges.GatherRed(pointSampler, gatherCenter, int2(2, 0));
    lpfloat4 edgesQ2 = edges.GatherRed(pointSampler, gatherCenter, int2(1, 2));

    AOTermType visQ0[4]; XeGTAO_GatherPartial(visibility, pointSampler, gatherCenter, int2(0, 0), visQ0);
    AOTermType visQ1[4]; XeGTAO_GatherPartial(visibility, pointSampler, gatherCenter, int2(2, 0), visQ1);
    AOTermType visQ2[4]; XeGTAO_GatherPartial(visibility, pointSampler, gatherCenter, int2(0, 2), visQ2);
    AOTermType visQ3[4]; XeGTAO_GatherPartial(visibility, pointSampler, gatherCenter, int2(2, 2), visQ3);

    for (int side = 0; side < 2; side++)
    {
        const int2 pixCoord = int2(pixCoordBase.x + side, pixCoordBase.y);

        lpfloat4 edgesL_LRTB = XeGTAO_UnpackEdges((side == 0) ? (edgesQ0.x) : (edgesQ0.y));
        lpfloat4 edgesT_LRTB = XeGTAO_UnpackEdges((side == 0) ? (edgesQ0.z) : (edgesQ1.w));
        lpfloat4 edgesR_LRTB = XeGTAO_UnpackEdges((side == 0) ? (edgesQ1.x) : (edgesQ1.y));
        lpfloat4 edgesB_LRTB = XeGTAO_UnpackEdges((side == 0) ? (edgesQ2.w) : (edgesQ2.z));

        edgesC_LRTB[side] = XeGTAO_UnpackEdges((side == 0) ? (edgesQ0.y) : (edgesQ1.x));

        // Edges aren't perfectly symmetrical: edge detection algorithm does not guarantee that a left edge on the right pixel will match the right edge on the left pixel (although
        // they will match in majority of cases). This line further enforces the symmetricity, creating a slightly sharper blur. Works real nice with TAA.
        edgesC_LRTB[side] *= lpfloat4(edgesL_LRTB.y, edgesR_LRTB.x, edgesT_LRTB.w, edgesB_LRTB.z);

        // this allows some small amount of AO leaking from neighbours if there are 3 or 4 edges; this reduces both spatial and temporal aliasing
        const lpfloat leak_threshold = 2.5; const lpfloat leak_strength = 0.5;
        lpfloat edginess = (saturate(4.0 - leak_threshold - dot(edgesC_LRTB[side], lpfloat4(1))) / (4 - leak_threshold)) * leak_strength;
        edgesC_LRTB[side] = saturate(edgesC_LRTB[side] + edginess);

        // for diagonals; used by first and second pass
        weightTL[side] = diagWeight * (edgesC_LRTB[side].x * edgesL_LRTB.z + edgesC_LRTB[side].z * edgesT_LRTB.x);
        weightTR[side] = diagWeight * (edgesC_LRTB[side].z * edgesT_LRTB.y + edgesC_LRTB[side].y * edgesR_LRTB.z);
        weightBL[side] = diagWeight * (edgesC_LRTB[side].w * edgesB_LRTB.x + edgesC_LRTB[side].x * edgesL_LRTB.w);
        weightBR[side] = diagWeight * (edgesC_LRTB[side].y * edgesR_LRTB.w + edgesC_LRTB[side].w * edgesB_LRTB.y);

        // first pass
        AOTermType ssaoValue = (side == 0) ? (visQ0[1]) : (visQ1[0]);
        AOTermType ssaoValueL = (side == 0) ? (visQ0[0]) : (visQ0[1]);
        AOTermType ssaoValueT = (side == 0) ? (visQ0[2]) : (visQ1[3]);
        AOTermType ssaoValueR = (side == 0) ? (visQ1[0]) : (visQ1[1]);
        AOTermType ssaoValueB = (side == 0) ? (visQ2[2]) : (visQ3[3]);
        AOTermType ssaoValueTL = (side == 0) ? (visQ0[3]) : (visQ0[2]);
        AOTermType ssaoValueBR = (side == 0) ? (visQ3[3]) : (visQ3[2]);
        AOTermType ssaoValueTR = (side == 0) ? (visQ1[3]) : (visQ1[2]);
        AOTermType ssaoValueBL = (side == 0) ? (visQ2[3]) : (visQ2[2]);

        lpfloat sumWeight = blurAmount;
        AOTermType sum = ssaoValue * sumWeight;

        XeGTAO_AddSample(ssaoValueL, edgesC_LRTB[side].x, sum, sumWeight);
        XeGTAO_AddSample(ssaoValueR, edgesC_LRTB[side].y, sum, sumWeight);
        XeGTAO_AddSample(ssaoValueT, edgesC_LRTB[side].z, sum, sumWeight);
        XeGTAO_AddSample(ssaoValueB, edgesC_LRTB[side].w, sum, sumWeight);

        XeGTAO_AddSample(ssaoValueTL, weightTL[side], sum, sumWeight);
        XeGTAO_AddSample(ssaoValueTR, weightTR[side], sum, sumWeight);
        XeGTAO_AddSample(ssaoValueBL, weightBL[side], sum, sumWeight);
        XeGTAO_AddSample(ssaoValueBR, weightBR[side], sum, sumWeight);

        aoTerm[side] = sum / sumWeight;

        XeGTAO_Output(uint2(pixCoord), outputTexture, aoTerm[side], finalApply);
    }
}
