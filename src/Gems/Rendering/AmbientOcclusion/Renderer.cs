using System.Drawing;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The gem: it finds how much of the ambient light reaches each pixel of each view, with AMD's CACAO, and writes it at
/// each surface into the renderer's <see cref="SurfaceImages.SurfaceOcclusion"/>, which its shading reads.
/// </summary>
/// <remarks>
/// A port of <c>cacaoDispatch</c> and <c>ffxCacaoUpdateConstants</c> in sdk/src/components/cacao/ffx_cacao.cpp of the
/// FidelityFX SDK, version 1.1.4, commit c6efa6bf (CACAO 1.4), MIT (THIRD-PARTY-NOTICES.md). Its passes run in the
/// lighting stage, after the prepass: the depths of four layers in 4 levels, the generation with quality level High,
/// the blur that keeps to the edges, and the pass that puts the layers together. They run at half the view's size, as
/// the source's downsampled mode. Changes from the source: the pass of the surfaces brings the result to each pixel,
/// in place of the bilateral upscale, and the generation reads the normals of the prepass, so no pass prepares them.
/// The sample pattern is the same in each frame, so the result does not need a temporal gem.
/// </remarks>
public sealed class Renderer : Disposable, IGem, IRenderFrom<GBuffer>
{
    /// <summary>
    /// The levels of the depth that the generation reads.
    /// </summary>
    private const int DepthMipLevels = 4;

    /// <summary>
    /// The layers that hold each a pixel of each 2 by 2 pixels.
    /// </summary>
    private const int LayerCount = 4;

    // The settings are FFX_CACAO_DEFAULT_SETTINGS of sdk/include/FidelityFX/host/ffx_cacao.h, at the commit of the
    // port. ffxCacaoUpdateConstants turns them into the constants.

    /// <summary>
    /// The metres of the sphere around a point in which a surface occludes its ambient light.
    /// </summary>
    private const float Radius = 1.2f;

    /// <summary>
    /// The strength of the occlusion, as the host multiplies it: <c>shadowMultiplier</c>, 1, times 4.3.
    /// </summary>
    private const float ShadowStrength = 1 * 4.3f;

    /// <summary>
    /// The power that the visibility is raised to before the blur.
    /// </summary>
    private const float ShadowPower = 1.5f;

    /// <summary>
    /// The most occlusion, before <see cref="ShadowPower"/>.
    /// </summary>
    private const float ShadowClamp = 0.98f;

    /// <summary>
    /// Limits the occlusion of a surface by itself.
    /// </summary>
    private const float HorizonAngleThreshold = 0.06f;

    /// <summary>
    /// The metres from the camera at which the occlusion starts to fade out.
    /// </summary>
    private const float FadeOutFrom = 50;

    /// <summary>
    /// The metres from the camera at which no occlusion is left.
    /// </summary>
    private const float FadeOutTo = 300;

    /// <summary>
    /// How well the blur keeps to the edges, from 0 to 1.
    /// </summary>
    private const float Sharpness = 0.98f;

    /// <summary>
    /// The strength of the occlusion by the pixels side by side.
    /// </summary>
    private const float DetailShadowStrength = 0.5f;

    /// <summary>
    /// <c>blurPassCount</c>: how many times the one dispatch of the blur blurs, as <c>EdgeSensitiveBlur2</c>.
    /// </summary>
    private const int BlurPassCount = 2;

    private readonly ShaderEntry _prepareDepths;

    private readonly ShaderEntry _generate;

    private readonly ShaderEntry _blur;

    private readonly ShaderEntry _apply;

    private readonly ShaderEntry _surfaces;

    /// <summary>
    /// Makes the gem, and registers its debug view, <c>AmbientOcclusion.Raw</c>, which a renderer's shading draws from
    /// the image that the gem writes.
    /// </summary>
    public Renderer(Assets assets, DebugViews debugViews)
    {
        Track(
            debugViews.Register(
                new SurfaceDebugView(
                    "AmbientOcclusion",
                    "Raw",
                    "The visibility that CACAO gives each pixel, before the material.",
                    SurfaceDebugView.SurfaceOcclusion,
                    OutputMode.RawValue
                )
            )
        );
        _prepareDepths = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "PrepareDownsampledDepthsAndMips");
        _generate = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "GenerateQ2");
        _blur = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "EdgeSensitiveBlur2");
        _apply = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "Apply");
        _surfaces = ShaderEntry.Create(assets, "AmbientOcclusion/Surfaces", "WriteSurfaceOcclusion");
    }

    /// <summary>
    /// Records the view's ambient occlusion.
    /// </summary>
    /// <remarks>
    /// Nothing is occluded while its shaders build, or when what it reads or writes is not made. A capture view gets no
    /// occlusion: its faces show only in reflections, where the occlusion is too small to see.
    /// </remarks>
    public void Render(in RenderFrame frame, RenderGraph graph, in GBuffer gbuffer)
    {
        if (
            gbuffer.View.CaptureOf is not null
            || !graph.IsReady(frame, _prepareDepths, _generate, _blur, _apply, _surfaces)
        )
            return;

        RenderView view = gbuffer.View;

        // ffxCacaoUpdateBufferSizeInfo: the passes run at half the view's size, and a layer is half of that.
        Size half = new((view.Size.Width + 1) / 2, (view.Size.Height + 1) / 2);
        Size layer = new((half.Width + 1) / 2, (half.Height + 1) / 2);

        // The layers lie side by side in one texture. A multiple of 8 keeps them apart in each level of the depths.
        Size stride = new((layer.Width + 7) / 8 * 8, (layer.Height + 7) / 8 * 8);
        GpuTexture depths = graph.GetTexture(
            frame,
            new TextureDescription(
                AmbientOcclusionResources.CacaoDeinterleavedDepths,
                stride.Width * 2,
                stride.Height * 2,
                GpuFormat.R32Sfloat,
                Levels: DepthMipLevels
            )
        );
        GpuTexture ping = graph.GetTexture(
            frame,
            new TextureDescription(
                AmbientOcclusionResources.CacaoSsaoPing,
                stride.Width * 2,
                stride.Height * 2,
                GpuFormat.R16G16Unorm
            )
        );
        GpuTexture pong = graph.GetTexture(
            frame,
            new TextureDescription(
                AmbientOcclusionResources.CacaoSsaoPong,
                stride.Width * 2,
                stride.Height * 2,
                GpuFormat.R16G16Unorm
            )
        );
        GpuTexture output = graph.GetTexture(
            frame,
            new TextureDescription(
                AmbientOcclusionResources.AmbientOcclusion,
                half.Width,
                half.Height,
                GpuFormat.R8Unorm
            )
        );
        CacaoConstants row = CreateConstants(view.Matrices.ClipFromView) with
        {
            ViewWidth = (uint)view.Size.Width,
            ViewHeight = (uint)view.Size.Height,
            LayerWidth = (uint)layer.Width,
            LayerHeight = (uint)layer.Height,
            LayerStrideX = (uint)stride.Width,
            LayerStrideY = (uint)stride.Height,
            View = view.Row.Id,
            DepthIn = gbuffer.Depth.Id,
            NormalIn = gbuffer.Normal.Id,
            DeinterleavedDepth = depths.Id,
            SsaoBufferPing = ping.Id,
            SsaoBufferPong = pong.Id,
            Output = output.Id,
            LinearClampSampler = graph.GetSampler(frame, Samplers.LinearClamp).Id,
        };
        ImageRef surfaceOcclusion = graph.Write(SurfaceImages.SurfaceOcclusion, view.Size);
        SurfaceOcclusionConstants occlusion = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
            Occlusion = output.Id,
            DeinterleavedDepth = depths.Id,
            LayerStrideX = (uint)stride.Width,
            LayerStrideY = (uint)stride.Height,
            OcclusionWidth = (uint)half.Width,
            OcclusionHeight = (uint)half.Height,
            SurfaceOcclusion = surfaceOcclusion,
        };
        GpuBuffer passConstants = graph.GetConstants(frame, AmbientOcclusionResources.CacaoConstants, row);
        GpuBuffer occlusionConstants = graph.GetConstants(
            frame,
            AmbientOcclusionResources.SurfaceOcclusionConstants,
            occlusion
        );
        if (frame.LacksResource)
            return;

        GpuConstants header = new(passConstants.Id);
        graph
            .Compute("CACAO prepare depths", _prepareDepths, header, DeferredStage.Lighting)
            .Reads(passConstants, gbuffer.Depth)
            .Writes(depths)
            .DispatchOver(layer.Width, layer.Height);
        graph
            .Compute("CACAO generate", _generate, header, DeferredStage.Lighting)
            .Reads(passConstants, view.Row, gbuffer.Normal, depths)
            .Writes(ping)
            .DispatchOver(layer.Width, layer.Height, LayerCount);

        // A group of the blur reads 64 by 48 pixels. Its outer pixels miss what is past them, so it writes fewer.
        graph
            .Compute("CACAO blur", _blur, header, DeferredStage.Lighting)
            .Reads(passConstants, ping)
            .Writes(pong)
            .Dispatch(
                CountGroups(layer.Width, 64 - (2 * BlurPassCount)),
                CountGroups(layer.Height, 48 - (2 * BlurPassCount)),
                LayerCount
            );
        graph
            .Compute("CACAO apply", _apply, header, DeferredStage.Lighting)
            .Reads(passConstants, pong)
            .Writes(output)
            .DispatchOver(half.Width, half.Height);

        // The visibility at each surface, into the image that the shading reads.
        graph
            .Compute(
                "Occlusion of the surfaces",
                _surfaces,
                new GpuConstants(occlusionConstants.Id),
                DeferredStage.Lighting
            )
            .Reads(occlusionConstants, view.Row, gbuffer.Depth, gbuffer.Normal, output, depths)
            .Reads(gbuffer.Layers)
            .Writes(surfaceOcclusion)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    private static uint CountGroups(int pixels, int pixelsOfGroup) =>
        (uint)((pixels + pixelsOfGroup - 1) / pixelsOfGroup);

    /// <summary>
    /// CACAO's constants for a view with the projection <paramref name="proj"/>: a port of
    /// <c>ffxCacaoUpdateConstants</c> in ffx_cacao.cpp, without the sizes and the resources.
    /// </summary>
    /// <remarks>
    /// Magic's projection is reversed with no far plane, so the depth unpacks to <c>near / depth</c>: the first
    /// constant is <c>-near</c> and the second 0. Its view space is CACAO's, so the rest applies as it is.
    /// </remarks>
    private static CacaoConstants CreateConstants(in Matrix4x4 proj)
    {
        float tanHalfFovY = 1 / proj.M22;
        float tanHalfFovX = 1 / proj.M11;

        // 1.2 seems to be around the best trade off - 1.0 means on-screen radius will stop/slow growing when the
        // camera is at 1.0 distance, so, depending on FOV, basically filling up most of the screen
        float effectSamplingRadiusNearLimit = Radius * 1.2f / tanHalfFovY; // to keep the effect same regardless of FOV

        return new CacaoConstants
        {
            DepthUnpackConsts = new Vector2(-proj.M43, proj.M33),
            NdcToViewMul = new Vector2(tanHalfFovX * 2, tanHalfFovY * -2),
            NdcToViewAdd = new Vector2(tanHalfFovX * -1, tanHalfFovY * 1),
            EffectRadius = Radius,
            EffectShadowStrength = ShadowStrength,
            EffectShadowPow = ShadowPower,
            EffectShadowClamp = ShadowClamp,
            EffectFadeOutMul = -1 / (FadeOutTo - FadeOutFrom),
            EffectFadeOutAdd = (FadeOutFrom / (FadeOutTo - FadeOutFrom)) + 1,
            EffectHorizonAngleThreshold = HorizonAngleThreshold,
            EffectSamplingRadiusNearLimitRec = 1 / effectSamplingRadiusNearLimit,

            // if the depth precision is switched to 32bit float, this can be set to something closer to 1
            // (0.9999 is fine)
            DepthPrecisionOffsetMod = 0.9999f,
            NegRecEffectRadius = -1 / Radius,
            InvSharpness = 1 - Sharpness,
            DetailAOStrength = DetailShadowStrength,
        };
    }
}
