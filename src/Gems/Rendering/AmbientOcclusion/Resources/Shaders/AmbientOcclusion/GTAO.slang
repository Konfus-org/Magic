// The passes of XeGTAO: a port of the compute shaders of Source/Rendering/Shaders/vaGTAO.hlsl of Intel's XeGTAO,
// version 1.30, commit a5b1686c, MIT (THIRD-PARTY-NOTICES.md). Copyright (C) 2016-2021, Intel Corporation.
// Renderer.cs records them as vaGTAO::Compute in Source/Rendering/Effects/vaGTAO.cpp does.
//
// Changes from the source:
// - The resources and the constant buffer come through the heap: the pass header's x is the heap id of
//   GTAOPassConstants, and a denoise pass gets its source and its output in the header's y and z, which vaGTAO.cpp
//   swaps between the passes.
// - XE_GTAO_HILBERT_LUT_AVAILABLE is not set: SpatioTemporalNoise computes HilbertIndex in place, the source's other
//   path. Magic has no 16-bit integer texture for the source's R16_UINT look-up texture.
// - LoadNormal decodes Magic's prepass normal: a world normal as n * 0.5 + 0.5 in A2B10G10R10. It turns the normal into
//   view space with the view matrix, as the source's disabled branch for world-space normals does. Magic's view space
//   is XeGTAO's: +X right, +Y up and +Z forward.
// - The main pass has the Medium preset alone, CSGTAOMedium: 2 slices of 2 steps.
// - The passes run at half the view's size (Renderer.cs). A pixel of a pass is the pixel of the view at 2 times its
//   place, so the main pass loads the normal there.
// - The finalApply of a denoise pass is a plain bool, as each entry passes a literal.
module "AmbientOcclusion/GTAO";
import Core.Heap;
import Core.Pass;
import ForwardRendering.View;
import AmbientOcclusion.XeGTAO;

public static const uint XE_GTAO_NUMTHREADS_X = 8; // these can be changed
public static const uint XE_GTAO_NUMTHREADS_Y = 8; // these can be changed

// The twin of GtaoPassConstants in Renderer.cs: XeGTAO's constants and the resources of the passes.
public struct GTAOPassConstants
{
    public GTAOConstants consts;
    public ViewRef view;
    // The prepass depth, reversed.
    public TextureRef srcRawDepth;
    // The prepass world normal, as n * 0.5 + 0.5.
    public TextureRef srcNormalmap;
    // XeGTAO's view-space depth, in XE_GTAO_DEPTH_MIP_LEVELS levels.
    public TextureRef workingDepth;
    public TextureRef workingAOTerm;
    public TextureRef workingEdges;
    // A sampler with point filters and clamped edges, as the source's D3D12_FILTER_MIN_MAG_MIP_POINT one.
    public SamplerRef samplerPointClamp;
}

// Engine-specific screen & temporal noise loader
lpfloat2 SpatioTemporalNoise(uint2 pixCoord, uint temporalIndex) // without TAA, temporalIndex is always 0
{
    // Hilbert curve driving R2 (see https://www.shadertoy.com/view/3tB3z3)
    uint index = HilbertIndex(pixCoord.x, pixCoord.y);
    index += 288 * (temporalIndex % 64); // why 288? tried out a few and that's the best so far (with XE_HILBERT_LEVEL 6U) - but there's probably better :)
    // R2 sequence - see http://extremelearning.com.au/unreasonable-effectiveness-of-quasirandom-sequences/
    return lpfloat2(frac(0.5 + float(index) * float2(0.75487766624669276005, 0.5698402909980532659114)));
}

lpfloat3 LoadNormal(GTAOPassConstants constants, int2 pos)
{
    float3 encodedNormal = constants.srcNormalmap.Load(pos, 0).xyz;
    float3 normal = normalize(encodedNormal * 2.0 - 1.0);

    // compute worldspace to viewspace here if your engine stores normals in worldspace
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    normal = view.direction_world_to_view(normal);

    return (lpfloat3)normal;
}

[shader("compute")]
[numthreads(8, 8, 1)] // note: in CSPrefilterDepths16x16 each is thread group handles a 16x16 block (with [numthreads(8, 8, 1)] and each logical thread handling a 2x2 block)
public void CSPrefilterDepths16x16(uint2 dispatchThreadID : SV_DispatchThreadID, uint2 groupThreadID : SV_GroupThreadID)
{
    GTAOPassConstants constants = LoadConstants<GTAOPassConstants>();
    uint depths = constants.workingDepth.id;
    StorageRef outWorkingDepthMIP0 = { depths, 0 };
    StorageRef outWorkingDepthMIP1 = { depths, 1 };
    StorageRef outWorkingDepthMIP2 = { depths, 2 };
    StorageRef outWorkingDepthMIP3 = { depths, 3 };
    StorageRef outWorkingDepthMIP4 = { depths, 4 };
    XeGTAO_PrefilterDepths16x16(dispatchThreadID, groupThreadID, constants.consts, constants.srcRawDepth, constants.samplerPointClamp,
        outWorkingDepthMIP0, outWorkingDepthMIP1, outWorkingDepthMIP2, outWorkingDepthMIP3, outWorkingDepthMIP4);
}

[shader("compute")]
[numthreads(XE_GTAO_NUMTHREADS_X, XE_GTAO_NUMTHREADS_Y, 1)]
public void CSGTAOMedium(const uint2 pixCoord : SV_DispatchThreadID)
{
    GTAOPassConstants constants = LoadConstants<GTAOPassConstants>();
    StorageRef outWorkingAOTerm = { constants.workingAOTerm.id, 0 };
    StorageRef outWorkingEdges = { constants.workingEdges.id, 0 };
    // g_samplerPointClamp is a sampler with D3D12_FILTER_MIN_MAG_MIP_POINT filter and D3D12_TEXTURE_ADDRESS_MODE_CLAMP addressing mode
    XeGTAO_MainPass(pixCoord, 2, 2, SpatioTemporalNoise(pixCoord, uint(constants.consts.NoiseIndex)), LoadNormal(constants, int2(pixCoord) * 2), constants.consts,
        constants.workingDepth, constants.samplerPointClamp, outWorkingAOTerm, outWorkingEdges);
}

void Denoise(const uint2 dispatchThreadID, const bool finalApply)
{
    GTAOPassConstants constants = LoadConstants<GTAOPassConstants>();
    PassHeader header = GetPassHeader();
    TextureRef srcWorkingAOTerm = { header.y };
    StorageRef outAOTerm = { header.z, 0 };
    const uint2 pixCoordBase = dispatchThreadID * uint2(2, 1); // we're computing 2 horizontal pixels at a time (performance optimization)
    // g_samplerPointClamp is a sampler with D3D12_FILTER_MIN_MAG_MIP_POINT filter and D3D12_TEXTURE_ADDRESS_MODE_CLAMP addressing mode
    XeGTAO_Denoise(pixCoordBase, constants.consts, srcWorkingAOTerm, constants.workingEdges, constants.samplerPointClamp, outAOTerm, finalApply);
}

[shader("compute")]
[numthreads(XE_GTAO_NUMTHREADS_X, XE_GTAO_NUMTHREADS_Y, 1)]
public void CSDenoisePass(const uint2 dispatchThreadID : SV_DispatchThreadID)
{
    Denoise(dispatchThreadID, false);
}

[shader("compute")]
[numthreads(XE_GTAO_NUMTHREADS_X, XE_GTAO_NUMTHREADS_Y, 1)]
public void CSDenoiseLastPass(const uint2 dispatchThreadID : SV_DispatchThreadID)
{
    Denoise(dispatchThreadID, true);
}
