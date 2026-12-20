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

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// Bevy's temporal anti-aliasing (<c>bevy_anti_alias/src/taa/mod.rs</c>): the jitter of each frame, and the resolve of
/// each view's lit picture with its history, which upscales it to the output's size as Filament's TAA does.
/// </summary>
/// <remarks>
/// The jitter step runs once a frame, before the views, and asks them to draw
/// <see cref="TemporalAntiAliasingSettings.Upscaling"/> times smaller than their output. The resolve step runs for
/// each view. It writes the view's history, and reads the history that the frame before wrote, which the render graph
/// keeps. Render thread.
/// </remarks>
public sealed class Renderer(TemporalAntiAliasingSettings settings, Assets assets)
    : IGem,
        IRenderInto<TemporalJitter>,
        IRender<TaaInputs, Picture>
{
    /// <summary>
    /// Bevy's <c>MipBias</c> default, which a camera with temporal anti-aliasing requires.
    /// </summary>
    private const float MipBias = -1;

    private readonly ShaderEntry _resolve = ShaderEntry.Create(assets, "TemporalAntiAliasing/Taa", "ResolveTaa");

    /// <summary>
    /// How much smaller than its output each view draws.
    /// </summary>
    public TemporalAntiAliasingSettings Settings { get; } = settings;

    /// <summary>
    /// The jitter step: Bevy's <c>prepare_taa_jitter</c>, the offset of this frame from the sequence.
    /// </summary>
    /// <remarks>
    /// Bevy's offset moves the picture right and down for a positive offset, as Magic's views apply it.
    /// </remarks>
    public TemporalJitter? Render(in RenderFrame frame, RenderGraph graph)
    {
        float upscaling = Math.Max(Settings.Upscaling, 1);

        return new TemporalJitter(GetJitter(frame.Index, upscaling), 1 / upscaling, MipBias - MathF.Log2(upscaling));
    }

    /// <summary>
    /// The resolve step: Bevy's <c>temporal_anti_alias</c> and <c>prepare_taa_history_textures</c> for one view.
    /// </summary>
    /// <returns>
    /// The resolved picture, or none while the shader builds, when it failed, or when what the pass reads or writes is
    /// not made. Then the steps that take it use the lit picture.
    /// </returns>
    public Picture? Render(in RenderFrame frame, RenderGraph graph, in TaaInputs input)
    {
        // A capture view has no jitter, and the gem that asked for it keeps its picture as it is.
        if (input.GBuffer.View.CaptureOf is not null || !graph.IsReady(frame, _resolve))
            return null;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        Size size = view.OutputSize;
        TextureDescription history = new(
            TemporalAntiAliasingResources.TaaHistory,
            size.Width,
            size.Height,
            GpuFormat.R16G16B16A16Sfloat
        );
        // None after a frame that did not resolve. Then the pass starts again from the lit picture.
        GpuTexture read = graph.GetPrevious(frame, history);
        GpuTexture write = graph.GetTexture(frame, history);
        // The output's picture is also read back, as the HDR screenshot of the view.
        GpuTexture output = graph.GetTexture(
            frame,
            history with
            {
                Id = TemporalAntiAliasingResources.TaaOutput,
                Usage = history.Usage | TextureUsages.CopySource,
            }
        );

        TaaConstants constants = new()
        {
            ViewTarget = input.Picture.Hdr,
            History = read,
            Motion = gbuffer.Motion,
            Depth = gbuffer.Depth,
            NearestSampler = graph.GetSampler(frame, Samplers.NearestClamp),
            LinearSampler = graph.GetSampler(frame, Samplers.LinearClamp),
            OutViewTarget = output,
            OutHistory = write,
            Reset = read.IsNone ? 1u : 0u,
            Jitter = view.Matrices.Jitter,
            Scale = size.Width / (float)view.Size.Width,
        };
        GpuBuffer buffer = graph.GetConstants(frame, TemporalAntiAliasingResources.TaaConstants, constants);
        if (frame.LacksResource)
            return null;

        graph
            .Compute("TAA", _resolve, new GpuConstants(buffer.Id), DeferredStage.Resolve)
            .Reads(buffer, input.Picture.Hdr, read, gbuffer.Motion, gbuffer.Depth)
            .Writes(output, write)
            .DispatchOver(size.Width, size.Height);

        return input.Picture with
        {
            Hdr = output,
            Size = size,
        };
    }

    /// <summary>
    /// The jitter of frame <paramref name="index"/> in pixels: Filament's <c>HALTON_23_SCALED</c> pattern, the Halton
    /// sequence (2, 3) less 0.5 (Halton, "On the efficiency of certain quasi-random sequences of points in evaluating
    /// multi-dimensional integrals", Numerische Mathematik 2, 1960; the pattern is from Filament,
    /// <c>PostProcessManager.cpp</c>, commit 56fd585c, as THIRD-PARTY-NOTICES.md lists), which starts again after 8 points for each pixel of the output in a pixel drawn, when
    /// a view draws <paramref name="upscaling"/> times smaller than its output.
    /// </summary>
    private static Vector2 GetJitter(uint index, float upscaling)
    {
        uint phaseCount = Math.Clamp((uint)MathF.Ceiling(8 * upscaling * upscaling), 8, 128);
        uint point = (index % phaseCount) + 1;

        return new Vector2(GetHalton(point, 2) - 0.5f, GetHalton(point, 3) - 0.5f);
    }

    /// <summary>
    /// Point <paramref name="index"/> of the Halton sequence of <paramref name="radix"/>, 0 to 1.
    /// </summary>
    private static float GetHalton(uint index, uint radix)
    {
        float part = 1;
        float point = 0;
        while (index > 0)
        {
            part /= radix;
            point += part * (index % radix);
            index /= radix;
        }

        return point;
    }
}

/// <summary>
/// What the resolve step takes: the G-buffer of the view, and its picture.
/// </summary>
public readonly record struct TaaInputs(GBuffer GBuffer, Picture Picture);
