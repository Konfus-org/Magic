using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// What the ambient occlusion takes for each view: the view, the surfaces that the renderer drew, and the
/// jitter of a temporal gem, if one blends the frames.
/// </summary>
public readonly record struct OcclusionInputs(GBuffer GBuffer, DrawnSurfaces Surfaces, TemporalJitter? Jitter);

/// <summary>
/// Finds how much of the ambient light reaches each pixel of each view, with Intel's XeGTAO (Jimenez et al.,
/// "Practical Real-Time Strategies for Accurate Indirect Occlusion", 2016), and writes it at each surface into
/// Core's <see cref="SurfaceImages.SurfaceOcclusion"/>, which its shading reads.
/// </summary>
/// <remarks>
/// A port of <c>vaGTAO::Compute</c> in XeGTAO's Source/Rendering/Effects/vaGTAO.cpp, version 1.30, commit a5b1686c,
/// MIT (THIRD-PARTY-NOTICES.md). Its passes run in the lighting stage, after the prepass: the depths to view space in
/// 5 levels, the main pass with the Medium preset, and the passes of the blur that keeps to the edges. Changes from
/// the source: the main pass has the Medium preset alone; the working AO terms are R8G8B8A8_UNORM with the bent
/// normals of XE_GTAO_COMPUTE_BENT_NORMALS, not R32_UINT; the depths
/// are 32-bit; there are no normals from the depth and no ray traced reference. The passes run at half the view's
/// size, as Filament's default <c>AmbientOcclusionOptions::resolution</c> of 0.5, and the pass of the surfaces brings the
/// result to each pixel with the depth of each pixel of the passes.
/// </remarks>
public sealed class Renderer : IRenderFrom<OcclusionInputs>
{
    /// <summary>
    /// XeGTAO's <c>XE_GTAO_DEPTH_MIP_LEVELS</c>.
    /// </summary>
    private const int DepthMipLevels = 5;

    /// <summary>
    /// XeGTAO's <c>GTAOSettings</c> defaults: the metres of the sphere around a point in which a surface occludes its
    /// ambient light, in view space.
    /// </summary>
    private const float Radius = 0.5f;

    /// <summary>
    /// What <see cref="Radius"/> is multiplied by, against the biases of the screen. XeGTAO tuned it against a ray
    /// traced reference.
    /// </summary>
    private const float RadiusMultiplier = 1.457f;

    /// <summary>
    /// The part of the radius, at its outer edge, over which a sample counts less and less.
    /// </summary>
    private const float FalloffRange = 0.615f;

    /// <summary>
    /// How the samples along a slice spread: more puts more of them near the centre, where small crevices are.
    /// </summary>
    private const float SampleDistributionPower = 2;

    /// <summary>
    /// The power that the visibility is raised to.
    /// </summary>
    private const float FinalValuePower = 2.2f;

    /// <summary>
    /// How soon the samples read smaller levels of the depth: more is faster, but less stable.
    /// </summary>
    private const float DepthMipSamplingOffset = 3.3f;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _prefilterDepths;

    private readonly ShaderEntry _mainPass;

    private readonly ShaderEntry _denoiseLastPass;

    private readonly ShaderEntry _surfaces;

    internal Renderer(Assets assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _prefilterDepths = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSPrefilterDepths16x16");
        _mainPass = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSGTAOMedium");
        _denoiseLastPass = PassShaders.GetEntry(assets, "AmbientOcclusion/GTAO", "CSDenoiseLastPass");
        _surfaces = PassShaders.GetEntry(assets, "AmbientOcclusion/Surfaces", "cs_surface_occlusion");
    }

    /// <summary>
    /// Records the view's ambient occlusion.
    /// </summary>
    /// <remarks>
    /// Nothing is occluded while its shaders build, or when what it reads or writes is not made.
    /// </remarks>
    public void Render(in RenderFrame frame, RenderGraph graph, in OcclusionInputs input)
    {
        GpuState state = _gpu.GetState(_prefilterDepths, _mainPass, _denoiseLastPass, _surfaces);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "Ambient occlusion is not drawn", "a shader of XeGTAO was not built.");

        if (state != GpuState.Ready)
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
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
        Result<GpuTexture> outputAO = _gpu.GetTransientTexture(
            new TextureDescription("Ambient occlusion", width, height, GpuFormat.R8G8B8A8Unorm),
            view.Index
        );
        Result<GpuBuffer> passConstants = _gpu.GetBuffer(
            new BufferDescription("XeGTAO constants", Marshal.SizeOf<GtaoPassConstants>()),
            view.Index
        );
        Result<GpuBuffer> occlusionConstants = _gpu.GetBuffer(
            new BufferDescription("Surface occlusion constants", Marshal.SizeOf<SurfaceOcclusionConstants>()),
            view.Index
        );
        Result<GpuSampler> samplerPointClamp = _gpu.GetSampler(Samplers.NearestClamp);
        Result asked = Result.FindFailure(
            workingDepths,
            workingEdges,
            workingAOTerm,
            outputAO,
            passConstants,
            occlusionConstants,
            samplerPointClamp
        );
        if (!asked.Ok)
        {
            frame.Fail(RenderFailure.Resource, "Ambient occlusion is not drawn", asked.Error);

            return;
        }

        // vaGTAO::UpdateConstants: the frame counter turns the noise only when a temporal gem blends the frames.
        uint frameCounter = input.Jitter is null ? 0 : view.FrameCount % 256;
        GtaoPassConstants row = new()
        {
            Consts = CreateGtaoConstants(new Size(width, height), view.Matrices.ClipFromView, frameCounter),
            View = view.Row.Id,
            SrcRawDepth = view.Depth.Id,
            SrcNormalmap = gbuffer.Normals.Id,
            WorkingDepth = workingDepths.Value.Id,
            WorkingAOTerm = workingAOTerm.Value.Id,
            WorkingEdges = workingEdges.Value.Id,
            SamplerPointClamp = samplerPointClamp.Value.Id,
        };
        ImageRef surfaceOcclusion = graph.Write(SurfaceImages.SurfaceOcclusion, view.Size);
        SurfaceOcclusionConstants occlusion = new()
        {
            View = view.Row.Id,
            Depth = view.Depth.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
            Layers = input.Surfaces.LayersId,
            Occlusion = outputAO.Value.Id,
            OcclusionDepth = workingDepths.Value.Id,
            OcclusionWidth = (uint)width,
            OcclusionHeight = (uint)height,
            SurfaceOcclusion = surfaceOcclusion,
        };
        if (!graph.Upload(passConstants.Value, [row]) || !graph.Upload(occlusionConstants.Value, [occlusion]))
        {
            frame.FailUpload("Ambient occlusion is not drawn");

            return;
        }

        GpuConstants header = new(passConstants.Value.Id);

        // Each thread group of CSPrefilterDepths16x16 handles a 16x16 block, each of its threads a 2x2 block.
        graph
            .Compute("XeGTAO prefilter depths", _prefilterDepths, header, RenderStage.Lighting)
            .Reads(passConstants.Value, view.Depth)
            .Writes(workingDepths.Value)
            .DispatchOver((width + 1) / 2, (height + 1) / 2);
        graph
            .Compute("XeGTAO main pass", _mainPass, header, RenderStage.Lighting)
            .Reads(passConstants.Value, view.Row, gbuffer.Normals, workingDepths.Value)
            .Writes(workingAOTerm.Value, workingEdges.Value)
            .DispatchOver(width, height);

        // XeGTAO's one denoise pass, the last, blurs the term, keeps to the edges and writes the output. Each thread
        // writes 2 pixels side by side.
        graph
            .Compute(
                "XeGTAO denoise last pass",
                _denoiseLastPass,
                new GpuConstants(passConstants.Value.Id, workingAOTerm.Value.Id, outputAO.Value.Id),
                RenderStage.Lighting
            )
            .Reads(passConstants.Value, workingAOTerm.Value, workingEdges.Value)
            .Writes(outputAO.Value)
            .DispatchOver((width + 1) / 2, height);

        // The term at each surface, into the image that the shading reads.
        graph
            .Compute(
                "Occlusion of the surfaces",
                _surfaces,
                new GpuConstants(occlusionConstants.Value.Id),
                RenderStage.Lighting
            )
            .Reads(occlusionConstants.Value, view.Row, view.Depth, outputAO.Value, workingDepths.Value)
            .Reads(input.Surfaces.LayerReads)
            .Writes(surfaceOcclusion)
            .DispatchOver(view.Size.Width, view.Size.Height);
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
    private static GtaoConstants CreateGtaoConstants(Size viewport, in Matrix4x4 projMatrix, uint frameCounter)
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
            EffectRadius = Radius,
            EffectFalloffRange = FalloffRange,
            DenoiseBlurBeta = 1.2f,
            RadiusMultiplier = RadiusMultiplier,
            SampleDistributionPower = SampleDistributionPower,
            FinalValuePower = FinalValuePower,
            DepthMipSamplingOffset = DepthMipSamplingOffset,
            NoiseIndex = (int)(frameCounter % 64),
        };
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
/// The twin of <c>SurfaceOcclusionConstants</c> in <c>AmbientOcclusion/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceOcclusionConstants
{
    public uint View;
    public uint Depth;
    public uint Width;
    public uint Height;
    public uint Layers;
    public uint Occlusion;
    public uint OcclusionDepth;
    public uint OcclusionWidth;
    public uint OcclusionHeight;
    public ImageRef SurfaceOcclusion;
}
