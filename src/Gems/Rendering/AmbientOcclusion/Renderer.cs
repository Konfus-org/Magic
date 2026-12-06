using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// What the ambient occlusion takes for each view: the view, and the jitter of a temporal gem, if one blends the
/// frames.
/// </summary>
public readonly record struct OcclusionInputs(ForwardView View, TemporalJitter? Jitter);

/// <summary>
/// Finds how much of the ambient light reaches each pixel of each view, with Intel's XeGTAO (Jimenez et al.,
/// "Practical Real-Time Strategies for Accurate Indirect Occlusion", 2016). The forward shading reads it through
/// <c>ForwardRendering/AmbientOcclusion.slang</c>.
/// </summary>
/// <remarks>
/// A port of <c>vaGTAO::Compute</c> in XeGTAO's Source/Rendering/Effects/vaGTAO.cpp, version 1.30, commit a5b1686c,
/// MIT (THIRD-PARTY-NOTICES.md). Its passes run in the lighting stage, after the prepass: the depths to view space in
/// 5 levels, the main pass with the Medium preset, and the passes of the blur that keeps to the edges. Changes from
/// the source: the main pass has the Medium preset alone; the working AO terms are R8G8B8A8_UNORM with the bent
/// normals of XE_GTAO_COMPUTE_BENT_NORMALS, not R32_UINT; the depths
/// are 32-bit; there are no normals from the depth and no ray traced reference. The passes run at half the view's
/// size, as Filament's default <c>AmbientOcclusionOptions::resolution</c> of 0.5, and the forward shading brings the
/// result to its pixel with the depth of each pixel of the passes.
/// </remarks>
public sealed class Renderer : IRender<OcclusionInputs, ForwardRendering.AmbientOcclusion>
{
    /// <summary>
    /// XeGTAO's <c>XE_GTAO_DEPTH_MIP_LEVELS</c>.
    /// </summary>
    private const int DepthMipLevels = 5;

    private readonly AmbientOcclusionSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _prefilterDepths;

    private readonly ShaderEntry _mainPass;

    private readonly ShaderEntry _denoisePass;

    private readonly ShaderEntry _denoiseLastPass;

    /// <summary>
    /// What the forward shading reads for each view, by its index: the constants, the ambient occlusion and its depths.
    /// </summary>
    private readonly List<GpuResource[]> _reads = [];

    internal Renderer(AmbientOcclusionSettings settings, AssetManager assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _prefilterDepths = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSPrefilterDepths16x16");
        _mainPass = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSGTAOMedium");
        _denoisePass = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSDenoisePass");
        _denoiseLastPass = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSDenoiseLastPass");
    }

    /// <summary>
    /// Records the view's ambient occlusion.
    /// </summary>
    /// <returns>
    /// The view's ambient occlusion, or none while its shaders build or when what it reads or writes is not made.
    /// </returns>
    public ForwardRendering.AmbientOcclusion? Render(in RenderFrame frame, RenderGraph graph, in OcclusionInputs input)
    {
        GpuState state = _gpu.GetState(_prefilterDepths, _mainPass, _denoisePass, _denoiseLastPass);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "Ambient occlusion is not drawn", "a shader of XeGTAO was not built.");

        if (state != GpuState.Ready)
            return null;

        ForwardView view = input.View;
        int width = (view.Size.Width + 1) / 2;
        int height = (view.Size.Height + 1) / 2;

        // vaGTAO::UpdateTexturesAndShaders: the working textures, with the 32-bit depths.
        Result<GpuTexture> workingDepths = _gpu.GetTransientTexture(
            new TextureDescription("XeGTAO working depths", width, height, GpuFormat.R32Sfloat, Levels: DepthMipLevels),
            view.Index
        );
        Result<GpuTexture> workingEdges = _gpu.GetTransientTexture(
            new TextureDescription("XeGTAO working edges", width, height, GpuFormat.R8Unorm),
            view.Index
        );
        Result<GpuTexture> workingAOTerm = _gpu.GetTransientTexture(
            new TextureDescription("XeGTAO working AO term", width, height, GpuFormat.R8G8B8A8Unorm),
            view.Index
        );
        Result<GpuTexture> workingAOTermPong = _gpu.GetTransientTexture(
            new TextureDescription("XeGTAO working AO term pong", width, height, GpuFormat.R8G8B8A8Unorm),
            view.Index
        );
        Result<GpuTexture> outputAO = _gpu.GetTransientTexture(
            new TextureDescription("Ambient occlusion", width, height, GpuFormat.R8G8B8A8Unorm),
            view.Index
        );
        Result<GpuBuffer> passConstants = _gpu.GetBuffer(
            new BufferDescription("XeGTAO constants", Marshal.SizeOf<GtaoPassConstants>()),
            view.Index
        );
        Result<GpuBuffer> occlusionConstants = _gpu.GetBuffer(
            new BufferDescription("Ambient occlusion constants", Marshal.SizeOf<AmbientOcclusionConstants>()),
            view.Index
        );
        Result<GpuSampler> samplerPointClamp = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Nearest,
                MipFilter = TextureFilter.Nearest,
                Wrap = TextureWrap.Clamp,
            }
        );
        Result asked = Result.FindFailure(
            workingDepths,
            workingEdges,
            workingAOTerm,
            workingAOTermPong,
            outputAO,
            passConstants,
            occlusionConstants,
            samplerPointClamp
        );
        if (!asked.Ok)
        {
            frame.Fail(RenderFailure.Resource, "Ambient occlusion is not drawn", asked.Error);

            return null;
        }

        // vaGTAO::UpdateConstants: the frame counter turns the noise only when a temporal gem blends the frames.
        uint frameCounter = input.Jitter is null ? 0 : view.FrameCount % 256;
        GtaoPassConstants row = new()
        {
            Consts = CreateGtaoConstants(new Size(width, height), _settings, view.Matrices.ClipFromView, frameCounter),
            View = view.View.Id,
            SrcRawDepth = view.Depth.Id,
            SrcNormalmap = view.Normals.Id,
            WorkingDepth = workingDepths.Value.Id,
            WorkingAOTerm = workingAOTerm.Value.Id,
            WorkingEdges = workingEdges.Value.Id,
            SamplerPointClamp = samplerPointClamp.Value.Id,
        };
        AmbientOcclusionConstants occlusion = new()
        {
            Occlusion = outputAO.Value.Id,
            Depth = workingDepths.Value.Id,
            Width = (uint)width,
            Height = (uint)height,
        };
        if (!graph.Upload(passConstants.Value, [row]) || !graph.Upload(occlusionConstants.Value, [occlusion]))
        {
            frame.Fail(RenderFailure.Resource, "Ambient occlusion is not drawn", "no room to upload.");

            return null;
        }

        GpuConstants header = new(passConstants.Value.Id);

        // Each thread group of CSPrefilterDepths16x16 handles a 16x16 block, each of its threads a 2x2 block.
        graph
            .Compute("XeGTAO prefilter depths", _prefilterDepths, header, ForwardStages.Lighting)
            .Reads(passConstants.Value, view.Depth)
            .Writes(workingDepths.Value)
            .DispatchOver((width + 1) / 2, (height + 1) / 2);
        graph
            .Compute("XeGTAO main pass", _mainPass, header, ForwardStages.Lighting)
            .Reads(passConstants.Value, view.View, view.Normals, workingDepths.Value)
            .Writes(workingAOTerm.Value, workingEdges.Value)
            .DispatchOver(width, height);

        // Even without denoising, a single last pass writes the term into the output. Each thread writes 2 pixels side
        // by side. Ping becomes pong, pong becomes ping.
        int passCount = Math.Max(1, _settings.DenoisePasses);
        GpuTexture ping = workingAOTerm.Value;
        GpuTexture pong = workingAOTermPong.Value;
        for (int i = 0; i < passCount; i++)
        {
            bool isLastPass = i == passCount - 1;
            GpuTexture destination = isLastPass ? outputAO.Value : pong;
            graph
                .Compute(
                    isLastPass ? "XeGTAO denoise last pass" : "XeGTAO denoise pass",
                    isLastPass ? _denoiseLastPass : _denoisePass,
                    new GpuConstants(passConstants.Value.Id, ping.Id, destination.Id),
                    ForwardStages.Lighting
                )
                .Reads(passConstants.Value, ping, workingEdges.Value)
                .Writes(destination)
                .DispatchOver((width + 1) / 2, height);
            (ping, pong) = (pong, ping);
        }

        GpuResource[] reads = GetReads(view.Index);
        reads[0] = occlusionConstants.Value;
        reads[1] = outputAO.Value;
        reads[2] = workingDepths.Value;

        return new ForwardRendering.AmbientOcclusion(occlusionConstants.Value, reads);
    }

    /// <summary>
    /// XeGTAO's constants for a view of <paramref name="viewport"/> with the projection
    /// <paramref name="projMatrix"/>: a port of <c>XeGTAO::GTAOUpdateConstants</c> in XeGTAO.h, with a row-major
    /// matrix.
    /// </summary>
    /// <remarks>
    /// Magic's projection is reversed with no far plane, so the depth unpacks to <c>near / depth</c>: the first
    /// constant is <c>-near</c> and the second 0. Its view space is XeGTAO's, so the rest applies as it is.
    /// </remarks>
    private static GtaoConstants CreateGtaoConstants(
        Size viewport,
        AmbientOcclusionSettings settings,
        in Matrix4x4 projMatrix,
        uint frameCounter
    )
    {
        Vector2 viewportPixelSize = new(1f / viewport.Width, 1f / viewport.Height);

        // float depthLinearizeMul = ( clipFar * clipNear ) / ( clipFar - clipNear );
        float depthLinearizeMul = -projMatrix.M43;

        // float depthLinearizeAdd = clipFar / ( clipFar - clipNear );
        float depthLinearizeAdd = projMatrix.M33;

        // correct the handedness issue. need to make sure this below is correct, but I think it is.
        if (depthLinearizeMul * depthLinearizeAdd < 0)
            depthLinearizeAdd = -depthLinearizeAdd;

        float tanHalfFovY = 1 / projMatrix.M22;
        float tanHalfFovX = 1 / projMatrix.M11;
        Vector2 ndcToViewMul = new(tanHalfFovX * 2, tanHalfFovY * -2);

        return new GtaoConstants
        {
            ViewportPixelSize = viewportPixelSize,
            DepthUnpackConsts = new Vector2(depthLinearizeMul, depthLinearizeAdd),
            NdcToViewMul = ndcToViewMul,
            NdcToViewAdd = new Vector2(tanHalfFovX * -1, tanHalfFovY * 1),
            NdcToViewMulXPixelSize = ndcToViewMul * viewportPixelSize,
            EffectRadius = settings.Radius,
            EffectFalloffRange = settings.FalloffRange,

            // A high value disables the denoise.
            DenoiseBlurBeta = settings.DenoisePasses == 0 ? 1e4f : 1.2f,
            RadiusMultiplier = settings.RadiusMultiplier,
            SampleDistributionPower = settings.SampleDistributionPower,
            ThinOccluderCompensation = settings.ThinOccluderCompensation,
            FinalValuePower = settings.FinalValuePower,
            DepthMipSamplingOffset = settings.DepthMipSamplingOffset,
            NoiseIndex = settings.DenoisePasses > 0 ? (int)(frameCounter % 64) : 0,
        };
    }

    /// <summary>
    /// The array of what the forward shading reads for <paramref name="view"/>, made on its first frame.
    /// </summary>
    private GpuResource[] GetReads(int view)
    {
        while (_reads.Count <= view)
        {
            _reads.Add(new GpuResource[3]);
        }

        return _reads[view];
    }
}

/// <summary>
/// XeGTAO's <c>GTAOConstants</c> of XeGTAO.h: the twin of <c>GTAOConstants</c> in <c>AmbientOcclusion/XeGTAO.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GtaoConstants
{
    /// <summary>
    /// 1 / the viewport's size.
    /// </summary>
    public Vector2 ViewportPixelSize;

    public Vector2 DepthUnpackConsts;

    public Vector2 NdcToViewMul;

    public Vector2 NdcToViewAdd;

    public Vector2 NdcToViewMulXPixelSize;

    /// <summary>
    /// The world (view space) maximum size of the shadow.
    /// </summary>
    public float EffectRadius;

    public float EffectFalloffRange;

    public float RadiusMultiplier;

    public float FinalValuePower;

    public float DenoiseBlurBeta;

    public float SampleDistributionPower;

    public float ThinOccluderCompensation;

    public float DepthMipSamplingOffset;

    /// <summary>
    /// frameIndex % 64 if using TAA or 0 otherwise.
    /// </summary>
    public int NoiseIndex;
}

/// <summary>
/// The twin of <c>GTAOPassConstants</c> in <c>AmbientOcclusion/GTAO.slang</c>: XeGTAO's constants and the heap ids of
/// what its passes read and write.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GtaoPassConstants
{
    public GtaoConstants Consts;

    public uint View;

    public uint SrcRawDepth;

    public uint SrcNormalmap;

    public uint WorkingDepth;

    public uint WorkingAOTerm;

    public uint WorkingEdges;

    public uint SamplerPointClamp;
}

/// <summary>
/// The twin of <c>AmbientOcclusionConstants</c> in <c>ForwardRendering/AmbientOcclusion.slang</c>: what the forward
/// shading reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct AmbientOcclusionConstants
{
    public uint Occlusion;

    public uint Depth;

    public uint Width;

    public uint Height;
}
