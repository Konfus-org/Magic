using System.Drawing;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The ambient occlusion of each view, from AMD's CACAO: how much of the ambient light reaches each surface.
/// </summary>
/// <remarks>
/// <para>
/// The result goes into the renderer's <see cref="SurfaceImages.SurfaceOcclusion"/>, which its shading reads.
/// </para>
/// <para>
/// A port of <c>cacaoDispatch</c> and <c>ffxCacaoUpdateConstants</c> in sdk/src/components/cacao/ffx_cacao.cpp of the
/// FidelityFX SDK (https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK), version 1.1.4, commit c6efa6bf (CACAO
/// 1.4), MIT (THIRD-PARTY-NOTICES.md). Its passes run in the lighting stage, after the prepass: the depths of four
/// layers in 4 levels, the generation with quality level High, the blur that keeps to the edges, and the pass that puts
/// the layers together. They run at half the view's size, as the source's downsampled mode. Changes from the source:
/// the pass of the surfaces brings the result to each pixel, in place of the bilateral upscale, and the generation
/// reads the normals of the prepass, so no pass prepares them. The sample pattern is the same in each frame, so the
/// result does not need a temporal gem.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // The levels of the depth that the generation reads.
    private const int DepthMipLevels = 4;

    // The layers that hold each a pixel of each 2 by 2 pixels.
    private const int LayerCount = 4;

    // What the host multiplies shadowMultiplier by in ffxCacaoUpdateConstants.
    private const float StrengthScale = 4.3f;

    // blurPassCount: how many times the one dispatch of the blur blurs, as EdgeSensitiveBlur2.
    private const int BlurPassCount = 2;

    private readonly AmbientOcclusionSettings _settings;

    private readonly ShaderEntry _prepareDepths;

    private readonly ShaderEntry _generate;

    private readonly ShaderEntry _blur;

    private readonly ShaderEntry _apply;

    private readonly ShaderEntry _surfaceOcclusion;

    internal Renderer(AmbientOcclusionSettings settings, Assets assets)
    {
        _settings = settings;
        _prepareDepths = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "PrepareDownsampledDepthsAndMips");
        _generate = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "GenerateQ2");
        _blur = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "EdgeSensitiveBlur2");
        _apply = ShaderEntry.Create(assets, "AmbientOcclusion/CACAO", "Apply");
        _surfaceOcclusion = ShaderEntry.Create(assets, "AmbientOcclusion/SurfaceOcclusion", "WriteSurfaceOcclusion");
    }

    /// <summary>
    /// Records the view's ambient occlusion.
    /// </summary>
    /// <remarks>
    /// Nothing is occluded while its shaders build, or when what it reads or writes is not made. A capture view gets no
    /// occlusion: its faces show only in reflections, where the occlusion is too small to see.
    /// </remarks>
    public void RenderOcclusion(in RenderFrame frame, RenderGraph graph, in GBuffer gbuffer)
    {
        if (
            gbuffer.View.CaptureOf is not null
            || !graph.IsReady(frame, _prepareDepths, _generate, _blur, _apply, _surfaceOcclusion)
        )
        {
            return;
        }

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
                LevelCount: DepthMipLevels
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
        CacaoConstants row = CreateConstants(_settings, view.Matrices.ClipFromView) with
        {
            ViewWidth = (uint)view.Size.Width,
            ViewHeight = (uint)view.Size.Height,
            LayerWidth = (uint)layer.Width,
            LayerHeight = (uint)layer.Height,
            LayerStrideX = (uint)stride.Width,
            LayerStrideY = (uint)stride.Height,
            View = view.Row,
            DepthIn = gbuffer.Depth,
            NormalIn = gbuffer.Normal,
            DeinterleavedDepth = depths,
            SsaoBufferPing = ping,
            SsaoBufferPong = pong,
            Output = output,
            LinearClampSampler = graph.GetSampler(frame, Samplers.LinearClamp),
        };
        ImageRef surfaceOcclusion = graph.Write(frame, SurfaceImages.SurfaceOcclusion, view.Size);
        WriteSurfaceOcclusionConstants occlusion = new()
        {
            View = view.Row,
            Depth = gbuffer.Depth,
            Normal = gbuffer.Normal,
            Layers = gbuffer.Layers,
            Occlusion = output,
            DeinterleavedDepth = depths,
            LayerStrideX = (uint)stride.Width,
            LayerStrideY = (uint)stride.Height,
            OcclusionWidth = (uint)half.Width,
            OcclusionHeight = (uint)half.Height,
            SurfaceOcclusion = surfaceOcclusion,
        };
        GpuBuffer passConstants = graph.GetConstants(frame, AmbientOcclusionResources.CacaoConstants, row);
        GpuBuffer occlusionConstants = graph.GetConstants(
            frame,
            AmbientOcclusionResources.WriteSurfaceOcclusionConstants,
            occlusion
        );
        if (frame.LacksResource)
            return;

        GpuConstants header = new(passConstants.Id);
        graph
            .Compute("Prepare CACAO depths", _prepareDepths, header, DeferredStage.Lighting)
            .Reads(passConstants, gbuffer.Depth)
            .Writes(depths)
            .DispatchOver(layer.Width, layer.Height);
        graph
            .Compute("Generate CACAO occlusion", _generate, header, DeferredStage.Lighting)
            .Reads(passConstants, view.Row, gbuffer.Normal, depths)
            .Writes(ping)
            .DispatchOver(layer.Width, layer.Height, LayerCount);

        // A group of the blur reads 64 by 48 pixels. Its outer pixels miss what is past them, so it writes fewer.
        graph
            .Compute("Blur CACAO occlusion", _blur, header, DeferredStage.Lighting)
            .Reads(passConstants, ping)
            .Writes(pong)
            .Dispatch(
                CountGroups(layer.Width, 64 - (2 * BlurPassCount)),
                CountGroups(layer.Height, 48 - (2 * BlurPassCount)),
                LayerCount
            );
        graph
            .Compute("Apply CACAO occlusion", _apply, header, DeferredStage.Lighting)
            .Reads(passConstants, pong)
            .Writes(output)
            .DispatchOver(half.Width, half.Height);

        // The visibility at each surface, into the image that the shading reads.
        graph
            .Compute(
                "Write surface occlusion",
                _surfaceOcclusion,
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

    // CACAO's constants for a view with the projection proj: a port of
    // ffxCacaoUpdateConstants in ffx_cacao.cpp, without the sizes and the resources.
    // Magic's projection is reversed with no far plane, so the depth unpacks to near / depth: the first
    // constant is -near and the second 0. Its view space is CACAO's, so the rest applies as it is.
    private static CacaoConstants CreateConstants(AmbientOcclusionSettings settings, in Matrix4x4 proj)
    {
        // Read one time each, as a setting can change during the frame.
        float radius = Math.Max(settings.Radius, 0.01f);
        float fadeOutFrom = settings.FadeOutFrom;
        float fadeOutTo = Math.Max(settings.FadeOutTo, fadeOutFrom + 0.01f);
        float tanHalfFovY = 1 / proj.M22;
        float tanHalfFovX = 1 / proj.M11;

        // 1.2 seems to be around the best trade off - 1.0 means on-screen radius will stop/slow growing when the
        // camera is at 1.0 distance, so, depending on FOV, basically filling up most of the screen
        float effectSamplingRadiusNearLimit = radius * 1.2f / tanHalfFovY; // to keep the effect same regardless of FOV

        return new CacaoConstants
        {
            DepthUnpackConsts = new Vector2(-proj.M43, proj.M33),
            NdcToViewMul = new Vector2(tanHalfFovX * 2, tanHalfFovY * -2),
            NdcToViewAdd = new Vector2(tanHalfFovX * -1, tanHalfFovY * 1),
            EffectRadius = radius,
            EffectShadowStrength = settings.Strength * StrengthScale,
            EffectShadowPow = settings.Power,
            EffectShadowClamp = settings.MaxOcclusion,
            EffectFadeOutMul = -1 / (fadeOutTo - fadeOutFrom),
            EffectFadeOutAdd = (fadeOutFrom / (fadeOutTo - fadeOutFrom)) + 1,
            EffectHorizonAngleThreshold = settings.HorizonAngleThreshold,
            EffectSamplingRadiusNearLimitRec = 1 / effectSamplingRadiusNearLimit,

            // if the depth precision is switched to 32bit float, this can be set to something closer to 1
            // (0.9999 is fine)
            DepthPrecisionOffsetMod = 0.9999f,
            NegRecEffectRadius = -1 / radius,
            InvSharpness = 1 - settings.Sharpness,
            DetailAOStrength = settings.DetailStrength,
        };
    }
}
