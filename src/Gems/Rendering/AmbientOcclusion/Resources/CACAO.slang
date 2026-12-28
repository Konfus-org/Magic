// The passes of CACAO, combined adaptive compute ambient occlusion: a port of the compute shaders of
// sdk/include/FidelityFX/gpu/cacao/ of AMD's FidelityFX SDK, version 1.1.4, commit c6efa6bf (CACAO 1.4), MIT
// (THIRD-PARTY-NOTICES.md): ffx_cacao_prepare.h, ffx_cacao_ssao_generation.h, ffx_cacao_edge_sensitive_blur.h,
// ffx_cacao_apply.h, ffx_cacao_utils.h and the resource reads of ffx_cacao_callbacks_glsl.h. Copyright (C) 2024
// Advanced Micro Devices, Inc. CACAO is an adaptation of Intel's ASSAO. Renderer.cs records the passes as
// cacaoDispatch of sdk/src/components/cacao/ffx_cacao.cpp does.
//
// CACAO splits its picture into four layers: each holds one pixel of each 2 by 2 pixels. The pixels of a layer turn the
// samples in the same five ways, so their reads of the depth lie near each other, and the blur runs in each layer.
//
// Changes from the source:
// - The resources and the constants come through the heap: the pass header's x is the heap id of CacaoConstants.
// - The heap has no texture arrays. The four layers are the four quarters of one texture, each
//   CacaoConstants.layerStride large, a multiple of 8, so that they stay apart in each of the 4 levels of the depth. A
//   read clamps or mirrors its texel inside its layer, where the source's samplers do.
// - The passes are those of the downsampled mode with quality level High: 12 pairs of samples, the levels of the depth
//   and the edges of the normals. The adaptive level, the importance map and the lower levels are not here, and the
//   parts that the source turns off at this level are not either: the tilt of the samples and the smaller radius at
//   the border of the screen.
// - Apply runs at half the view's size, where the source's downsampled mode has its bilateral upscale. The pass of the
//   surfaces (AmbientOcclusion/SurfaceOcclusion.slang) brings the result to each pixel, for the
//   transparency's layers too.
// - Apply adds 0.5 to the pixel: the center, as ASSAO's pixel shader gets it in SV_POSITION, which the offsets of the
//   samples count on. The source's compute pass leaves it out, which moves each sample by a quarter of a texel.
// - Apply writes the visibility as it is, where the source raises it to the power 2.2: the shading reads it as linear.
// - Apply returns for a thread outside the output, as GenerateQ2 does. Its groups of 8 can reach past half the view's
//   size, and the source's store there counts on D3D12, which drops a store out of bounds. Magic's device turns on no
//   robust image access, so Vulkan gives such a store no defined result.
// - The pass that prepares the normals is left out: the generation loads the normal of the prepass at the pixel of the
//   view. The edges compare the normals in the world, as a dot product is the same in each space.
// - The rotation and the scale of the samples come from GetPatternRotScale, the formula that ffxCacaoUpdateConstants
//   fills PatternRotScaleMatrices with. An array in the constants would stay in memory for each pixel.
// - Magic's depth is reversed with no far plane, so a view-space depth is near / depth. The sky, at depth 0, gets
//   65504, the largest depth that the source's R16_FLOAT holds.
// - depthPrecisionOffsetMod is 0.9999, which the source's comment gives for 32-bit depths. The source has 0.9992 for
//   its R16_FLOAT depths.
// - Magic has no 16-bit types (SHADER_STANDARDS.md): the code is the source's path without FFX_HALF. The blur packs two
//   values in one word as 16-bit UNORM, where the source has packHalf2x16. The values are from 0 to 1.
// - The AO term and its edges are in R16G16_UNORM, as Magic has no R8G8_UNORM. The edges have the same 8 bits in it.
module "AmbientOcclusion/CACAO";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import DeferredRendering.GBuffer;

// The twin of CacaoConstants in CacaoConstants.cs, which Renderer.cs fills as ffxCacaoUpdateConstants does.
public struct CacaoConstants
{
    // Multiply and add values for clip to view depth conversion.
    public float2 depthUnpackConsts;
    public float2 ndcToViewMul;
    public float2 ndcToViewAdd;
    // The radius in metres of the occlusion sphere.
    public float effectRadius;
    public float effectShadowStrength;
    public float effectShadowPow;
    public float effectShadowClamp;
    public float effectFadeOutMul;
    public float effectFadeOutAdd;
    // The least sine of the angle from a surface at which a sample occludes it, so that it does not occlude itself.
    public float effectHorizonAngleThreshold;
    public float effectSamplingRadiusNearLimitRec;
    public float depthPrecisionOffsetMod;
    public float negRecEffectRadius;
    public float invSharpness;
    public float detailAOStrength;
    public uint2 viewSize;
    // The pixels of one layer, and the pixels from a layer to the next in the textures that hold the four.
    public uint2 layerSize;
    public uint2 layerStride;
    public ViewRef view;
    // The prepass depth, reversed.
    public TextureRef depthIn;
    // The prepass world normal, as n * 0.5 + 0.5.
    public TextureRef normalIn;
    // The view-space depths of the layers, in 4 levels.
    public TextureRef deinterleavedDepth;
    // The AO term in x and its packed edges in y, before the blur and after it.
    public TextureRef ssaoBufferPing;
    public TextureRef ssaoBufferPong;
    // The visibility at half the view's size.
    public TextureRef output;
    public SamplerRef linearClampSampler;
}

static const uint NUM_TAPS = 12;

static const float4 g_samplePatternMain[NUM_TAPS] = {
    { 0.78488064, 0.56661671, 1.500000, -0.126083 },
    { 0.26022232, -0.29575172, 1.500000, -1.064030 },
    { 0.10459357, 0.08372527, 1.110000, -2.730563 },
    { -0.68286800, 0.04963045, 1.090000, -0.498827 },
    { -0.13570161, -0.64190155, 1.250000, -0.532765 },
    { -0.26193795, -0.08205118, 0.670000, -1.783245 },
    { -0.61177456, 0.66664219, 0.710000, -0.044234 },
    { 0.43675563, 0.25119025, 0.610000, -1.167283 },
    { 0.07884444, 0.86618668, 0.640000, -0.459002 },
    { -0.12790935, -0.29869005, 0.600000, -1.729424 },
    { -0.04031125, 0.02413622, 0.600000, -4.792042 },
    { 0.16201244, -0.52851415, 0.790000, -1.067055 },
};

static const float PI = 3.1415926535897932384626433832795;
static const float MAX_VIEWSPACE_DEPTH = 65504.0;
static const uint DEPTH_MIP_LEVELS = 4;
// values from 0.0 - 1.0, 1.0 means max weighting (will cause artifacts, 0.8 is more reasonable)
static const float HALOING_REDUCTION_AMOUNT = 0.6;
// use 0-0.1 for super-sharp normal-based edges
static const float NORMAL_BASED_EDGES_DOT_THRESHOLD = 0.5;
// best noise/quality/performance tradeoff, found empirically
static const float DEPTH_MIPS_GLOBAL_OFFSET = -4.3;

// The layers

// The place in its 2 by 2 pixels of the pixel that a layer holds.
uint2 GetLayerPixel(uint layer)
{
    return uint2(layer % 2, layer / 2);
}

uint2 GetLayerOffset(CacaoConstants constants, uint layer)
{
    return GetLayerPixel(layer) * constants.layerStride;
}

// A coordinate past an edge, mirrored at it: the source's g_PointMirrorSampler.
int2 GetMirroredTexel(int2 texel, int2 size)
{
    texel = select(texel < 0, -1 - texel, texel);
    texel = select(texel >= size, 2 * size - 1 - texel, texel);
    return clamp(texel, int2(0), size - 1);
}

// The view-space depth of a pixel of half the view's size, from the texture that holds the four layers.
public float LoadHalfSizeDepth(TextureRef deinterleavedDepth, uint2 layerStride, uint2 pixel)
{
    return deinterleavedDepth.Load(pixel / 2 + (pixel % 2) * layerStride, 0).x;
}

float LoadViewspaceDepth(CacaoConstants constants, int2 coord, uint layer)
{
    uint2 texel = uint2(GetMirroredTexel(coord, int2(constants.layerSize)));
    return constants.deinterleavedDepth.Load(texel + GetLayerOffset(constants, layer), 0).x;
}

// The nearest depth to uv of a layer, at the nearest level to mip.
float SampleViewspaceDepthMip(CacaoConstants constants, float2 uv, float mip, uint layer)
{
    uint level = uint(clamp(mip + 0.5, 0.0, float(DEPTH_MIP_LEVELS - 1)));
    int2 size = max(int2(constants.layerSize >> level), int2(1));
    uint2 texel = uint2(clamp(int2(floor(uv * float2(size))), int2(0), size - 1));
    return constants.deinterleavedDepth.Load(texel + (GetLayerOffset(constants, layer) >> level), level).x;
}

// The normal of the prepass in the world, at a pixel of a layer.
float3 LoadWorldNormal(CacaoConstants constants, int2 coord, uint layer)
{
    uint2 inside = uint2(clamp(coord, int2(0), int2(constants.layerSize) - 1));
    uint2 pixel = 2 * (2 * inside + GetLayerPixel(layer));
    return DecodeNormal(constants.normalIn.Load(min(pixel, constants.viewSize - 1), 0).xyz);
}

// ffx_cacao_utils.h

// packing/unpacking for edges; 2 bits per edge mean 4 gradient values (0, 0.33, 0.66, 1) for smoother transitions!
float PackEdges(float4 edgesLRTB)
{
    edgesLRTB = round(saturate(edgesLRTB) * 3.05);
    return dot(edgesLRTB, float4(64.0 / 255.0, 16.0 / 255.0, 4.0 / 255.0, 1.0 / 255.0));
}

float4 UnpackEdges(float _packedVal, float invSharpness)
{
    uint packedVal = uint(_packedVal * 255.5);
    float4 edgesLRTB;
    edgesLRTB.x = float((packedVal >> 6) & 0x03) / 3.0;
    edgesLRTB.y = float((packedVal >> 4) & 0x03) / 3.0;
    edgesLRTB.z = float((packedVal >> 2) & 0x03) / 3.0;
    edgesLRTB.w = float((packedVal >> 0) & 0x03) / 3.0;

    return saturate(edgesLRTB + invSharpness);
}

float ScreenSpaceToViewSpaceDepth(CacaoConstants constants, float screenDepth)
{
    if (screenDepth <= 0.0)
        return MAX_VIEWSPACE_DEPTH;

    float viewspaceDepth = constants.depthUnpackConsts.x / (constants.depthUnpackConsts.y - screenDepth);
    return min(viewspaceDepth, MAX_VIEWSPACE_DEPTH);
}

float4 CalculateEdges(float centerZ, float leftZ, float rightZ, float topZ, float bottomZ)
{
    // slope-sensitive depth-based edge detection
    float4 edgesLRTB = float4(leftZ, rightZ, topZ, bottomZ) - centerZ;
    float4 edgesLRTBSlopeAdjusted = edgesLRTB + edgesLRTB.yxwz;
    edgesLRTB = min(abs(edgesLRTB), abs(edgesLRTBSlopeAdjusted));
    return saturate(1.3 - edgesLRTB / (centerZ * 0.040));
}

float3 NDCToViewSpace(CacaoConstants constants, float2 pos, float viewspaceDepth)
{
    return float3((constants.ndcToViewMul * pos + constants.ndcToViewAdd) * viewspaceDepth, viewspaceDepth);
}

// ffx_cacao_prepare.h

groupshared float s_PrepareDepthsAndMipsBuffer[4][8][8];

float MipSmartAverage(float4 depths)
{
    float closest = min(min(depths.x, depths.y), min(depths.z, depths.w));
    // The source's -1.0f / EffectRadius() * EffectRadius(), which is -1 for each radius.
    float falloffCalcMulSq = -1.0;
    float4 dists = depths - closest;
    float4 weights = saturate(dists * dists * falloffCalcMulSq + 1.0);
    return dot(weights, depths) / dot(weights, float4(1.0));
}

// The four layers of the depth at each second pixel of the view, in view space, and their levels.
[shader("compute")]
[numthreads(8, 8, 1)]
public void PrepareDownsampledDepthsAndMips(uint2 tid : SV_DispatchThreadID, uint2 gtid : SV_GroupThreadID)
{
    CacaoConstants constants = LoadConstants<CacaoConstants>();
    StorageRef depthMip0 = { constants.deinterleavedDepth.id, 0 };

    [unroll]
    for (uint layer = 0; layer < 4; layer++)
    {
        uint2 coord = min(4 * tid + 2 * GetLayerPixel(layer), constants.viewSize - 1);
        float depth = ScreenSpaceToViewSpaceDepth(constants, constants.depthIn.Load(coord, 0).x);
        s_PrepareDepthsAndMipsBuffer[layer][gtid.x][gtid.y] = depth;
        depthMip0.Store(tid + GetLayerOffset(constants, layer), float4(depth));
    }

    // Each thread goes on with one layer.
    uint depthArrayIndex = 2 * (gtid.y % 2) + (gtid.x % 2);
    uint2 depthArrayOffset = gtid % 2;
    uint2 bufferCoord = gtid - depthArrayOffset;

    [unroll]
    for (uint level = 1; level < DEPTH_MIP_LEVELS; level++)
    {
        // The pixels between two values of the level before in the buffer.
        uint spacing = 1u << (level - 1);
        bool stillAlive = all(gtid % (spacing * 2) == depthArrayOffset);
        GroupMemoryBarrierWithGroupSync();

        if (stillAlive)
        {
            float sample_00 = s_PrepareDepthsAndMipsBuffer[depthArrayIndex][bufferCoord.x][bufferCoord.y];
            float sample_01 = s_PrepareDepthsAndMipsBuffer[depthArrayIndex][bufferCoord.x][bufferCoord.y + spacing];
            float sample_10 = s_PrepareDepthsAndMipsBuffer[depthArrayIndex][bufferCoord.x + spacing][bufferCoord.y];
            float sample_11 = s_PrepareDepthsAndMipsBuffer[depthArrayIndex][bufferCoord.x + spacing]
                [bufferCoord.y + spacing];

            float avg = MipSmartAverage(float4(sample_00, sample_01, sample_10, sample_11));
            StorageRef depthMip = { constants.deinterleavedDepth.id, level };
            depthMip.Store((tid + GetLayerOffset(constants, depthArrayIndex)) >> level, float4(avg));
            s_PrepareDepthsAndMipsBuffer[depthArrayIndex][bufferCoord.x][bufferCoord.y] = avg;
        }
    }
}

// ffx_cacao_ssao_generation.h

// PatternRotScaleMatrices of ffxCacaoUpdateConstants: x and y its first row, z and w its second.
float4 GetPatternRotScale(uint passId, uint subPass)
{
    // spmap, { 0, 1, 4, 3, 2 }
    float a = float(passId);
    float b = float(subPass < 2 ? subPass : 6 - subPass);
    float angle0 = (a + b / 5.0) * PI * 0.5;
    float sa = sin(angle0);
    float ca = cos(angle0);
    float scale = 1.0 + (a - 1.5 + (b - 2.0) / 5.0) * 0.07;
    return float4(ca, -sa, -sa, -ca) * scale;
}

// all vectors in viewspace
float CalculatePixelObscurance(CacaoConstants constants, float3 pixelNormal, float3 hitDelta, float falloffCalcMulSq)
{
    float lengthSq = dot(hitDelta, hitDelta);
    float NdotD = dot(pixelNormal, hitDelta) / sqrt(lengthSq);

    float falloffMult = max(0.0, lengthSq * falloffCalcMulSq + 1.0);

    return max(0.0, NdotD - constants.effectHorizonAngleThreshold) * falloffMult;
}

// What each sample of a pixel reads: its layer, its position and its normal in view space, and the falloff.
struct PixelInputs
{
    uint layer;
    float3 pixCenterPos;
    float3 pixelNormal;
    float falloffCalcMulSq;
}

// FFX_CACAO_SSAOTapInner: the obscurance of the sample at samplingUV times its weight in x, and its weight in y.
float2 GetTap(CacaoConstants constants, PixelInputs pixel, float2 samplingUV, float mipLevel, float weightMod)
{
    // get depth at sample
    float viewspaceSampleZ = SampleViewspaceDepthMip(constants, samplingUV, mipLevel, pixel.layer);

    // convert to viewspace
    float3 hitPos = NDCToViewSpace(constants, samplingUV, viewspaceSampleZ);
    float3 hitDelta = hitPos - pixel.pixCenterPos;

    float obscurance = CalculatePixelObscurance(constants, pixel.pixelNormal, hitDelta, pixel.falloffCalcMulSq);

    float reduct = max(0.0, -hitDelta.z); // cheaper, less correct version
    reduct = saturate(reduct * constants.negRecEffectRadius + 2.0); // saturate( 2.0 - reduct / EffectRadius() );
    float weight = HALOING_REDUCTION_AMOUNT * reduct + (1.0 - HALOING_REDUCTION_AMOUNT);
    weight *= weightMod;
    return float2(obscurance * weight, weight);
}

// The AO term and the edges of each pixel of each layer: FFX_CACAO_GenerateQ2.
[shader("compute")]
[numthreads(8, 8, 1)]
public void GenerateQ2(uint3 tid : SV_DispatchThreadID)
{
    CacaoConstants constants = LoadConstants<CacaoConstants>();
    if (any(tid.xy >= constants.layerSize))
        return;

    int2 coord = int2(tid.xy);
    uint layer = tid.z;
    float2 inverseLayerSize = 1.0 / float2(constants.layerSize);

    // get this pixel's viewspace depth
    float pixZ = LoadViewspaceDepth(constants, coord, layer);

    // get left right top bottom neighboring pixels for edge detection
    float pixLZ = LoadViewspaceDepth(constants, coord + int2(-1, 0), layer);
    float pixRZ = LoadViewspaceDepth(constants, coord + int2(1, 0), layer);
    float pixTZ = LoadViewspaceDepth(constants, coord + int2(0, -1), layer);
    float pixBZ = LoadViewspaceDepth(constants, coord + int2(0, 1), layer);

    float2 normalizedScreenPos = (float2(coord) + 0.5) * inverseLayerSize;
    float3 pixCenterPos = NDCToViewSpace(constants, normalizedScreenPos, pixZ);

    // Load this pixel's viewspace normal
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float3 worldNormal = LoadWorldNormal(constants, coord, layer);
    float3 pixelNormal = view.direction_world_to_view(worldNormal);

    float2 pixelDirRBViewspaceSizeAtCenterZ = pixCenterPos.z * constants.ndcToViewMul * inverseLayerSize;

    // calculate effect radius and fit our screen sampling pattern inside it
    // when too close, on-screen sampling disk will grow beyond screen size; limit this to avoid closeup temporal
    // artifacts
    float tooCloseLimitMod = saturate(length(pixCenterPos) * constants.effectSamplingRadiusNearLimitRec) * 0.8 + 0.2;
    float effectViewspaceRadius = constants.effectRadius * tooCloseLimitMod;
    // 0.85 is to reduce the radius to allow for more samples on a slope to still stay within influence
    float pixLookupRadiusMod = (0.85 * effectViewspaceRadius) / pixelDirRBViewspaceSizeAtCenterZ.x;
    // used to calculate falloff (both for AO samples and per-sample weights)
    float falloffCalcMulSq = -1.0 / (effectViewspaceRadius * effectViewspaceRadius);

    // calculate samples rotation/scaling
    float4 rs = GetPatternRotScale(layer, (tid.y * 2 + tid.x) % 5) * pixLookupRadiusMod;

    // Move center pixel slightly towards camera to avoid imprecision artifacts
    pixCenterPos *= constants.depthPrecisionOffsetMod;

    // edge mask for between this and left/right/top/bottom neighbor pixels (1 is no edge, 0 is edge)
    float4 edgesLRTB = CalculateEdges(pixZ, pixLZ, pixRZ, pixTZ, pixBZ);

    // adds a more high definition sharp effect, which gets blurred out (reuses left/right/top/bottom samples that we
    // used for edge detection)
    // approximate neighboring pixels positions (actually just deltas or "positions - pixCenterPos" )
    float3 viewspaceDirZNormalized = float3(pixCenterPos.xy / pixCenterPos.z, 1.0);
    float3 pixDeltaX = float3(pixelDirRBViewspaceSizeAtCenterZ.x, 0.0, 0.0);
    float3 pixDeltaY = float3(0.0, pixelDirRBViewspaceSizeAtCenterZ.y, 0.0);
    float3 pixLDelta = -pixDeltaX + viewspaceDirZNormalized * (pixLZ - pixCenterPos.z);
    float3 pixRDelta = pixDeltaX + viewspaceDirZNormalized * (pixRZ - pixCenterPos.z);
    float3 pixTDelta = -pixDeltaY + viewspaceDirZNormalized * (pixTZ - pixCenterPos.z);
    float3 pixBDelta = pixDeltaY + viewspaceDirZNormalized * (pixBZ - pixCenterPos.z);

    const float rangeReductionConst = 4.0; // this is to avoid various artifacts
    float modifiedFalloffCalcMulSq = rangeReductionConst * falloffCalcMulSq;

    float4 additionalObscurance;
    additionalObscurance.x = CalculatePixelObscurance(constants, pixelNormal, pixLDelta, modifiedFalloffCalcMulSq);
    additionalObscurance.y = CalculatePixelObscurance(constants, pixelNormal, pixRDelta, modifiedFalloffCalcMulSq);
    additionalObscurance.z = CalculatePixelObscurance(constants, pixelNormal, pixTDelta, modifiedFalloffCalcMulSq);
    additionalObscurance.w = CalculatePixelObscurance(constants, pixelNormal, pixBDelta, modifiedFalloffCalcMulSq);

    // the main obscurance & sample weight storage
    float2 sums = float2(constants.detailAOStrength * dot(additionalObscurance, edgesLRTB), 0.0);

    // Sharp normals also create edges - but this adds to the cost as well
    float4 normalEdgesLRTB;
    normalEdgesLRTB.x = dot(worldNormal, LoadWorldNormal(constants, coord + int2(-1, 0), layer));
    normalEdgesLRTB.y = dot(worldNormal, LoadWorldNormal(constants, coord + int2(1, 0), layer));
    normalEdgesLRTB.z = dot(worldNormal, LoadWorldNormal(constants, coord + int2(0, -1), layer));
    normalEdgesLRTB.w = dot(worldNormal, LoadWorldNormal(constants, coord + int2(0, 1), layer));
    edgesLRTB *= saturate(normalEdgesLRTB + NORMAL_BASED_EDGES_DOT_THRESHOLD);

    float mipOffset = log2(pixLookupRadiusMod) + DEPTH_MIPS_GLOBAL_OFFSET;
    PixelInputs pixel = { layer, pixCenterPos, pixelNormal, falloffCalcMulSq };

    [unroll]
    for (uint i = 0; i < NUM_TAPS; i++)
    {
        float4 newSample = g_samplePatternMain[i];
        float2 sampleOffset = float2(dot(rs.xy, newSample.xy), dot(rs.zw, newSample.xy));

        // snap to pixel center (more correct obscurance math, avoids artifacts)
        float2 uvOffset = round(sampleOffset) * inverseLayerSize;

        // calculate MIP based on the sample distance from the center, similar to as described
        // in http://graphics.cs.williams.edu/papers/SAOHPG12/.
        float mipLevel = newSample.w + mipOffset;

        sums += GetTap(constants, pixel, normalizedScreenPos + uvOffset, mipLevel, newSample.z);
        // for the second tap, just use the mirrored offset
        sums += GetTap(constants, pixel, normalizedScreenPos - uvOffset, mipLevel, newSample.z);
    }

    // calculate weighted average
    float obscurance = sums.x / sums.y;

    // calculate fadeout (1 close, gradient, 0 far)
    float fadeOut = saturate(pixCenterPos.z * constants.effectFadeOutMul + constants.effectFadeOutAdd);

    // Reduce the SSAO shadowing if we're on the edge to remove artifacts on edges:
    // when there's more than 2 opposite edges, start fading out the occlusion to reduce aliasing artifacts
    float edgeFadeoutFactor = saturate((1.0 - edgesLRTB.x - edgesLRTB.y) * 0.35)
        + saturate((1.0 - edgesLRTB.z - edgesLRTB.w) * 0.35);
    fadeOut *= saturate(1.0 - edgeFadeoutFactor);

    // strength
    obscurance = constants.effectShadowStrength * obscurance;

    // clamp
    obscurance = min(obscurance, constants.effectShadowClamp);

    // fadeout
    obscurance *= fadeOut;

    // conceptually switch to occlusion with the meaning being visibility (grows with visibility, occlusion == 1
    // implies full visibility), to be in line with what is more commonly used.
    float occlusion = 1.0 - obscurance;

    // modify the gradient
    // note: this cannot be moved to a later pass because of loss of precision after storing in the render target
    occlusion = pow(saturate(occlusion), constants.effectShadowPow);

    StorageRef ssaoBufferPing = { constants.ssaoBufferPing.id, 0 };
    ssaoBufferPing.Store(tid.xy + GetLayerOffset(constants, layer), float4(occlusion, PackEdges(edgesLRTB), 0.0, 0.0));
}

// ffx_cacao_edge_sensitive_blur.h

static const uint BLUR_WIDTH = 16;
static const uint BLUR_HEIGHT = 16;
// Each thread blurs a tile of 4 by 3 pixels. A word of the buffers holds 2 pixels side by side.
static const uint TILE_WIDTH = 4;
static const uint TILE_HEIGHT = 3;
static const uint HALF_TILE_WIDTH = TILE_WIDTH / 2;
static const uint ARRAY_WIDTH = HALF_TILE_WIDTH * BLUR_WIDTH + 2;
static const uint ARRAY_HEIGHT = TILE_HEIGHT * BLUR_HEIGHT + 2;

groupshared uint s_BlurFront[ARRAY_WIDTH][ARRAY_HEIGHT];
groupshared uint s_BlurBack[ARRAY_WIDTH][ARRAY_HEIGHT];

uint EncodeUnorm2x16(float2 values)
{
    uint2 bits = uint2(saturate(values) * 65535.0 + 0.5);
    return bits.x | (bits.y << 16);
}

float2 DecodeUnorm2x16(uint bits)
{
    return float2(float(bits & 0xffffu), float(bits >> 16)) / 65535.0;
}

// The two pixels of a word, of the front buffer or the back one.
float2 LoadBlurred(bool isFront, uint2 word)
{
    return DecodeUnorm2x16(isFront ? s_BlurFront[word.x][word.y] : s_BlurBack[word.x][word.y]);
}

// The four pixels of a row of a tile, from its first word.
float4 LoadBlurredRow(bool isFront, uint2 word)
{
    return float4(LoadBlurred(isFront, word), LoadBlurred(isFront, word + uint2(1, 0)));
}

void StoreBlurredRow(bool isFront, uint2 word, float4 values)
{
    if (isFront)
    {
        s_BlurFront[word.x][word.y] = EncodeUnorm2x16(values.xy);
        s_BlurFront[word.x + 1][word.y] = EncodeUnorm2x16(values.zw);
    }
    else
    {
        s_BlurBack[word.x][word.y] = EncodeUnorm2x16(values.xy);
        s_BlurBack[word.x + 1][word.y] = EncodeUnorm2x16(values.zw);
    }
}

// FFX_CACAO_CalcBlurredSampleF32_4 of the row at a word, from one buffer to the other.
void BlurRow(bool isFront, uint2 word, float4 packedEdges, float invSharpness)
{
    float4 center = LoadBlurredRow(isFront, word);
    float4 top = LoadBlurredRow(isFront, word - uint2(0, 1));
    float4 bottom = LoadBlurredRow(isFront, word + uint2(0, 1));
    float4 left = float4(LoadBlurred(isFront, word - uint2(1, 0)).y, center.xyz);
    float4 right = float4(center.yzw, LoadBlurred(isFront, word + uint2(2, 0)).x);

    uint4 packedVal = uint4(packedEdges * 255.5);
    float4 edgeLeft = saturate(float4((packedVal >> 6) & 0x03) / 3.0 + invSharpness);
    float4 edgeRight = saturate(float4((packedVal >> 4) & 0x03) / 3.0 + invSharpness);
    float4 edgeTop = saturate(float4((packedVal >> 2) & 0x03) / 3.0 + invSharpness);
    float4 edgeBottom = saturate(float4((packedVal >> 0) & 0x03) / 3.0 + invSharpness);

    float4 sum = center * 0.5 + left * edgeLeft + right * edgeRight + top * edgeTop + bottom * edgeBottom;
    float4 weight = 0.5 + edgeLeft + edgeRight + edgeTop + edgeBottom;
    StoreBlurredRow(!isFront, word, sum / weight);
}

// FFX_CACAO_LDSEdgeSensitiveBlur: blurs a layer blurPasses times in one dispatch. A group writes (64 - 2 * blurPasses)
// by (48 - 2 * blurPasses) pixels, as its outer pixels miss what is past them.
void BlurTile<let blurPasses : int>(uint2 tid, uint3 gid)
{
    CacaoConstants constants = LoadConstants<CacaoConstants>();
    uint2 layerOffset = GetLayerOffset(constants, gid.z);
    int2 tile = int2(uint2(TILE_WIDTH, TILE_HEIGHT) * tid);
    int2 groupSize = int2(uint2(TILE_WIDTH * BLUR_WIDTH, TILE_HEIGHT * BLUR_HEIGHT));
    int2 imageCoord = int2(gid.xy) * (groupSize - 2 * blurPasses) + tile - blurPasses;
    uint2 bufferCoord = uint2(HALF_TILE_WIDTH, TILE_HEIGHT) * tid + 1;

    float4 packedEdges[TILE_HEIGHT];
    [unroll]
    for (uint y = 0; y < TILE_HEIGHT; ++y)
    {
        float4 ssaoVals;
        [unroll]
        for (uint x = 0; x < TILE_WIDTH; ++x)
        {
            uint2 texel = uint2(GetMirroredTexel(imageCoord + int2(uint2(x, y)), int2(constants.layerSize)));
            float2 inputVal = constants.ssaoBufferPing.Load(texel + layerOffset, 0).xy;
            ssaoVals[x] = inputVal.x;
            packedEdges[y][x] = inputVal.y;
        }

        StoreBlurredRow(true, bufferCoord + uint2(0, y), ssaoVals);
    }

    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (int i = 0; i < blurPasses; ++i)
    {
        [unroll]
        for (uint y = 0; y < TILE_HEIGHT; ++y)
            BlurRow(i % 2 == 0, bufferCoord + uint2(0, y), packedEdges[y], constants.invSharpness);

        GroupMemoryBarrierWithGroupSync();
    }

    StorageRef ssaoBufferPong = { constants.ssaoBufferPong.id, 0 };
    [unroll]
    for (uint y = 0; y < TILE_HEIGHT; ++y)
    {
        float4 ssaoVal = LoadBlurredRow(blurPasses % 2 == 0, bufferCoord + uint2(0, y));
        [unroll]
        for (uint x = 0; x < TILE_WIDTH; ++x)
        {
            int2 at = int2(uint2(x, y));
            int2 texel = imageCoord + at;
            bool isOwn = all(tile + at >= blurPasses) && all(tile + at < groupSize - blurPasses);
            if (isOwn && all(texel < int2(constants.layerSize)))
                ssaoBufferPong.Store(uint2(texel) + layerOffset, float4(ssaoVal[x], packedEdges[y][x], 0.0, 0.0));
        }
    }
}

[shader("compute")]
[numthreads(BLUR_WIDTH, BLUR_HEIGHT, 1)]
public void EdgeSensitiveBlur2(uint2 tid : SV_GroupThreadID, uint3 gid : SV_GroupID)
{
    BlurTile<2>(tid, gid);
}

// ffx_cacao_apply.h

// The AO term of a layer at a place in its texels, filtered.
float SampleSSAO(CacaoConstants constants, float2 place, uint layer)
{
    float2 inside = clamp(place, float2(0.5), float2(constants.layerSize) - 0.5);
    float2 uv = (inside + float2(GetLayerOffset(constants, layer))) / float2(2 * constants.layerStride);
    return constants.ssaoBufferPong.SampleLevel(constants.linearClampSampler, uv, 0.0).x;
}

// Puts the four layers together at half the view's size, with a blur across them that keeps to the edges.
[shader("compute")]
[numthreads(8, 8, 1)]
public void Apply(uint2 coord : SV_DispatchThreadID)
{
    CacaoConstants constants = LoadConstants<CacaoConstants>();
    StorageRef output = { constants.output.id, 0 };
    if (any(coord >= output.GetSize()))
        return;

    float2 inPos = float2(coord) + 0.5;

    // calculate index in the four deinterleaved source array texture
    uint mx = coord.x % 2;
    uint my = coord.y % 2;
    uint ic = mx + my * 2; // center index
    uint ih = (1 - mx) + my * 2; // neighboring, horizontal
    uint iv = mx + (1 - my) * 2; // neighboring, vertical
    uint id = (1 - mx) + (1 - my) * 2; // diagonal

    float2 centerVal = constants.ssaoBufferPong.Load(coord / 2 + GetLayerOffset(constants, ic), 0).xy;
    float4 edgesLRTB = UnpackEdges(centerVal.y, constants.invSharpness);

    // convert index shifts to sampling offsets
    float fmx = float(mx);
    float fmy = float(my);

    // in case of an edge, push sampling offsets away from the edge (towards pixel center)
    float fmxe = edgesLRTB.y - edgesLRTB.x;
    float fmye = edgesLRTB.w - edgesLRTB.z;

    // calculate final sampling offsets and sample using bilinear filter
    float aoH = SampleSSAO(constants, (inPos + float2(fmx + fmxe - 0.5, 0.5 - fmy)) * 0.5, ih);
    float aoV = SampleSSAO(constants, (inPos + float2(0.5 - fmx, fmy - 0.5 + fmye)) * 0.5, iv);
    float aoD = SampleSSAO(constants, (inPos + float2(fmx - 0.5 + fmxe, fmy - 0.5 + fmye)) * 0.5, id);

    // reduce weight for samples near edge - if the edge is on both sides, weight goes to 0
    float4 blendWeights;
    blendWeights.x = 1.0;
    blendWeights.y = (edgesLRTB.x + edgesLRTB.y) * 0.5;
    blendWeights.z = (edgesLRTB.z + edgesLRTB.w) * 0.5;
    blendWeights.w = (blendWeights.y + blendWeights.z) * 0.5;

    // calculate weighted average
    float blendWeightsSum = dot(blendWeights, float4(1.0));
    float ao = dot(float4(centerVal.x, aoH, aoV, aoD), blendWeights) / blendWeightsSum;
    output.Store(coord, float4(ao));
}
