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

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// Bevy's temporal anti-aliasing: the jitter of each frame, and the resolve of each view's lit picture with its
/// history.
/// </summary>
/// <remarks>
/// <para>
/// A port of <c>crates/bevy_anti_alias/src/taa/mod.rs</c> of Bevy v0.20.1 (https://github.com/bevyengine/bevy,
/// THIRD-PARTY-NOTICES.md). The resolve also upscales the picture to the output's size, as the TAA of Filament does
/// (https://github.com/google/filament, commit 56fd585c).
/// </para>
/// <para>
/// The jitter step runs for each view, before the view is made, from the part of its output's size that Core draws it
/// at (<see cref="RenderViews.RenderScale"/>). The resolve step runs for each view. It upscales at most
/// <see cref="MaxUpscaling"/> times on each axis, and the output upscales the rest. It writes the view's history, and
/// reads the history that the frame before wrote, which the render graph keeps. Render thread.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // Bevy's MipBias default, which a camera with temporal anti-aliasing requires.
    private const float MipBias = -1;

    // The most that the resolve upscales on each axis: TemporalAntiAliasingOptions.upscaling of Filament
    // (https://github.com/google/filament, commit 56fd585c) is 1 to 2. The resolve makes the clip box of the history
    // wider by the upscaling, as Filament does, so above this the box rejects no old history and the picture ghosts.
    private const float MaxUpscaling = 2;

    private readonly ShaderEntry _resolve;

    internal Renderer(Assets assets) => _resolve = ShaderEntry.Create(assets, "TemporalAntiAliasing/Taa", "ResolveTaa");

    /// <summary>
    /// The jitter step: Bevy's <c>prepare_taa_jitter</c>, the offset of this frame from the sequence.
    /// </summary>
    /// <remarks>
    /// Bevy's offset moves the picture right and down for a positive offset, as Magic's views apply it.
    /// </remarks>
    public static TemporalJitter? RenderJitter(in RenderFrame frame, RenderGraph _, in RenderViews views)
    {
        // Hard pixels: no jitter, and the resolve step leaves the picture.
        if (views.Filter == UpscalingFilter.Nearest)
            return null;

        float upscaling = Math.Clamp(1 / views.RenderScale, 1, MaxUpscaling);

        // The jitter in pixels: Filament's HALTON_23_SCALED pattern, the Halton sequence (2, 3) less 0.5 (Halton, "On
        // the efficiency of certain quasi-random sequences of points in evaluating multi-dimensional integrals",
        // Numerische Mathematik 2, 1960, https://link.springer.com/doi/10.1007/BF01386213; the pattern is from
        // Filament, https://github.com/google/filament, PostProcessManager.cpp, commit 56fd585c, as
        // THIRD-PARTY-NOTICES.md lists). It starts again after 8 points for each pixel of the output in a pixel drawn,
        // when a view draws upscaling times smaller than its output.
        uint phaseCount = Math.Clamp((uint)MathF.Ceiling(8 * upscaling * upscaling), 8, 128);
        uint point = (frame.Index % phaseCount) + 1;
        Vector2 jitter = new(GetHalton(point, 2) - 0.5f, GetHalton(point, 3) - 0.5f);

        return new TemporalJitter(jitter, MipBias - MathF.Log2(upscaling));
    }

    /// <summary>
    /// The resolve step: Bevy's <c>temporal_anti_alias</c> and <c>prepare_taa_history_textures</c> for one view.
    /// </summary>
    /// <returns>
    /// The resolved picture, or none while the shader builds, when it failed, or when what the pass reads or writes is
    /// not made. Then the steps that take it use the lit picture.
    /// </returns>
    public Picture? RenderResolve(in RenderFrame frame, RenderGraph graph, in TaaInputs input)
    {
        // A capture view has no jitter, and the gem that asked for it keeps its picture as it is.
        if (
            input.GBuffer.View.CaptureOf is not null
            || input.Views.Filter == UpscalingFilter.Nearest
            || !graph.IsReady(frame, _resolve)
        )
        {
            return null;
        }

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        // Past the most that the resolve upscales, the picture stays smaller than the output, which upscales the rest.
        Size size = new(
            Math.Min(view.OutputSize.Width, (int)(view.Size.Width * MaxUpscaling)),
            Math.Min(view.OutputSize.Height, (int)(view.Size.Height * MaxUpscaling))
        );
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
                Handle = TemporalAntiAliasingResources.TaaOutput,
                Usage = history.Usage | TextureUsages.CopySource,
            }
        );

        ResolveTaaConstants constants = new()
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
        GpuBuffer buffer = graph.GetConstants(frame, TemporalAntiAliasingResources.ResolveTaaConstants, constants);
        if (frame.LacksResource)
            return null;

        graph
            .Compute("Resolve TAA", _resolve, new GpuConstants(buffer.Id), DeferredStage.Resolve)
            .Reads(buffer, input.Picture.Hdr, read, gbuffer.Motion, gbuffer.Depth)
            .Writes(output, write)
            .DispatchOver(size.Width, size.Height);

        return input.Picture with
        {
            Hdr = output,
            Size = size,
        };
    }

    // Point index of the Halton sequence of radix, 0 to 1.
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
/// What the resolve step takes: the G-buffer of the view, its picture, and the frame's views for how the picture
/// gets larger.
/// </summary>
internal readonly record struct TaaInputs(GBuffer GBuffer, Picture Picture, RenderViews Views);
