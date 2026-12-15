using System.Drawing;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The gem: it finds how much of the ambient light reaches each pixel of each view, with Intel's XeGTAO (Jimenez et
/// al., "Practical Real-Time Strategies for Accurate Indirect Occlusion", 2016), and writes it at each surface into the
/// renderer's <see cref="SurfaceImages.SurfaceOcclusion"/>, which its shading reads.
/// </summary>
/// <remarks>
/// A port of <c>vaGTAO::Compute</c> in XeGTAO's Source/Rendering/Effects/vaGTAO.cpp, version 1.30, commit a5b1686c,
/// MIT (THIRD-PARTY-NOTICES.md). Its passes run in the lighting stage, after the prepass: the depths to view space in
/// 5 levels, the main pass with the Medium preset, and the one pass of the blur that keeps to the edges. Changes from
/// the source: the main pass has the Medium preset alone; the working AO terms are R8G8B8A8_UNORM with the bent
/// normals of XE_GTAO_COMPUTE_BENT_NORMALS, not R32_UINT; the depths are 32-bit; there are no normals from the depth
/// and no ray traced reference. The passes run at half the view's size, as Filament's default
/// <c>AmbientOcclusionOptions::resolution</c> of 0.5, and the pass of the surfaces brings the result to each pixel
/// with the depth of each pixel of the passes.
/// </remarks>
public sealed class Renderer : Disposable, IGem, IRenderFrom<OcclusionInputs>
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

    private readonly GpuResources _gpu;

    private readonly ShaderEntry _prefilterDepths;

    private readonly ShaderEntry _mainPass;

    private readonly ShaderEntry _denoiseLastPass;

    private readonly ShaderEntry _surfaces;

    /// <summary>
    /// Makes the gem, and registers its debug views, <c>AmbientOcclusion.Raw</c> and
    /// <c>AmbientOcclusion.BentNormal</c>, which a renderer's shading draws from the image that the gem writes.
    /// </summary>
    public Renderer(Assets assets, GpuResources gpu, DebugViews debugViews)
    {
        _gpu = gpu;
        Track(
            debugViews.Register(
                new SurfaceDebugView(
                    "AmbientOcclusion",
                    "Raw",
                    "The visibility that XeGTAO gives each pixel, before the material.",
                    SurfaceDebugView.SurfaceOcclusion,
                    OutputMode.RawValue
                )
            )
        );
        Track(
            debugViews.Register(
                new SurfaceDebugView(
                    "AmbientOcclusion",
                    "BentNormal",
                    "XeGTAO's bent normal in the world, each axis from -1 to 1 as 0 to 1.",
                    SurfaceDebugView.BentNormal,
                    OutputMode.RawValue
                )
            )
        );
        _prefilterDepths = ShaderEntry.Create(assets, "AmbientOcclusion/GTAO", "CSPrefilterDepths16x16");
        _mainPass = ShaderEntry.Create(assets, "AmbientOcclusion/GTAO", "CSGTAOMedium");
        _denoiseLastPass = ShaderEntry.Create(assets, "AmbientOcclusion/GTAO", "CSDenoiseLastPass");
        _surfaces = ShaderEntry.Create(assets, "AmbientOcclusion/Surfaces", "WriteSurfaceOcclusion");
    }

    /// <summary>
    /// Records the view's ambient occlusion.
    /// </summary>
    /// <remarks>
    /// Nothing is occluded while its shaders build, or when what it reads or writes is not made.
    /// </remarks>
    public void Render(in RenderFrame frame, RenderGraph graph, in OcclusionInputs input)
    {
        if (!_gpu.IsReady(frame, _prefilterDepths, _mainPass, _denoiseLastPass, _surfaces))
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        int width = (view.Size.Width + 1) / 2;
        int height = (view.Size.Height + 1) / 2;

        // vaGTAO::UpdateTexturesAndShaders: the working textures, with the 32-bit depths.
        GpuTexture workingDepths = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("XeGTAO working depths", width, height, GpuFormat.R32Sfloat, Levels: DepthMipLevels)
        );
        GpuTexture workingEdges = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("XeGTAO working edges", width, height, GpuFormat.R8Unorm)
        );
        GpuTexture workingAOTerm = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("XeGTAO working AO term", width, height, GpuFormat.R8G8B8A8Unorm)
        );
        GpuTexture outputAO = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("Ambient occlusion", width, height, GpuFormat.R8G8B8A8Unorm)
        );
        GpuSampler samplerPointClamp = _gpu.GetSampler(frame, Samplers.NearestClamp);

        // vaGTAO::UpdateConstants: the frame counter turns the noise only when a temporal gem blends the frames.
        uint frameCounter = input.Jitter is null ? 0 : view.FrameCount % 256;
        GTAOPassConstants row = new()
        {
            Consts = CreateGTAOConstants(new Size(width, height), view.Matrices.ClipFromView, frameCounter),
            View = view.Row.Id,
            SrcRawDepth = gbuffer.Depth.Id,
            SrcNormalmap = gbuffer.Normal.Id,
            WorkingDepth = workingDepths.Id,
            WorkingAOTerm = workingAOTerm.Id,
            WorkingEdges = workingEdges.Id,
            SamplerPointClamp = samplerPointClamp.Id,
        };
        ImageRef surfaceOcclusion = graph.Write(SurfaceImages.SurfaceOcclusion, view.Size);
        SurfaceOcclusionConstants occlusion = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Layers = gbuffer.Layers.Id,
            Occlusion = outputAO.Id,
            OcclusionDepth = workingDepths.Id,
            OcclusionWidth = (uint)width,
            OcclusionHeight = (uint)height,
            SurfaceOcclusion = surfaceOcclusion,
        };
        GpuBuffer passConstants = _gpu.GetConstants(frame, "XeGTAO constants", row);
        GpuBuffer occlusionConstants = _gpu.GetConstants(frame, "Surface occlusion constants", occlusion);
        if (frame.LacksResource)
            return;

        GpuConstants header = new(passConstants.Id);

        // Each thread group of CSPrefilterDepths16x16 handles a 16x16 block, each of its threads a 2x2 block.
        graph
            .Compute("XeGTAO prefilter depths", _prefilterDepths, header, DeferredStage.Lighting)
            .Reads(passConstants, gbuffer.Depth)
            .Writes(workingDepths)
            .DispatchOver((width + 1) / 2, (height + 1) / 2);
        graph
            .Compute("XeGTAO main pass", _mainPass, header, DeferredStage.Lighting)
            .Reads(passConstants, view.Row, gbuffer.Normal, workingDepths)
            .Writes(workingAOTerm, workingEdges)
            .DispatchOver(width, height);

        // XeGTAO's one denoise pass, the last, blurs the term, keeps to the edges and writes the output. Each thread
        // writes 2 pixels side by side.
        graph
            .Compute(
                "XeGTAO denoise last pass",
                _denoiseLastPass,
                new GpuConstants(passConstants.Id, workingAOTerm.Id, outputAO.Id),
                DeferredStage.Lighting
            )
            .Reads(passConstants, workingAOTerm, workingEdges)
            .Writes(outputAO)
            .DispatchOver((width + 1) / 2, height);

        // The term at each surface, into the image that the shading reads.
        graph
            .Compute(
                "Occlusion of the surfaces",
                _surfaces,
                new GpuConstants(occlusionConstants.Id),
                DeferredStage.Lighting
            )
            .Reads(occlusionConstants, view.Row, gbuffer.Depth, outputAO, workingDepths)
            .Reads(gbuffer.Layers)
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
    private static GTAOConstants CreateGTAOConstants(Size viewport, in Matrix4x4 projMatrix, uint frameCounter)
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

        return new GTAOConstants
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
/// What the ambient occlusion takes for each view: the G-buffer of the view, which the renderer drew, and the jitter
/// of a temporal gem, if one blends the frames.
/// </summary>
public readonly record struct OcclusionInputs(GBuffer GBuffer, TemporalJitter? Jitter);
