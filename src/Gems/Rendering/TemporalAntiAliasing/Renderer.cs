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

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// Bevy's temporal anti-aliasing (<c>bevy_anti_alias/src/taa/mod.rs</c>): the jitter of each frame, and the resolve of
/// each view's lit picture with its history, which upscales it to the output's size as Filament's TAA does.
/// </summary>
/// <remarks>
/// The jitter step runs once a frame, before the views, and asks them to draw <see cref="Upscaling"/> times smaller
/// than their output. The resolve step runs for each view, and keeps two history textures for each view: it reads one
/// and writes the other, in turn each frame. Render thread.
/// </remarks>
public sealed class Renderer(GpuResources gpu, Assets assets)
    : IGem,
        IRenderInto<TemporalJitter>,
        IRender<TaaInputs, Picture>
{
    /// <summary>
    /// Bevy's <c>MipBias</c> default, which a camera with temporal anti-aliasing requires.
    /// </summary>
    private const float MipBias = -1;

    /// <summary>
    /// How much smaller than its output a view draws, on each axis: Filament's
    /// <c>TemporalAntiAliasingOptions.upscaling</c>.
    /// </summary>
    private const float Upscaling = 1.5f;

    private readonly GpuResources _gpu = gpu;

    private readonly ShaderEntry _resolve = ShaderEntry.Create(assets, "TemporalAntiAliasing/Taa", "ResolveTaa");

    /// <summary>
    /// The frame in which each view last resolved, by the view's index. The history of a view holds its picture only
    /// when the view resolved in the frame before.
    /// </summary>
    private readonly List<LastRun> _resolvedFrames = [];

    /// <summary>
    /// The jitter step: Bevy's <c>prepare_taa_jitter</c>, the offset of this frame from the sequence.
    /// </summary>
    /// <remarks>
    /// Bevy's offset moves the picture right and down for a positive offset, as Magic's views apply it.
    /// </remarks>
    public TemporalJitter? Render(in RenderFrame frame, RenderGraph graph) =>
        new TemporalJitter(GetJitter(frame.Index), 1 / Upscaling, MipBias - MathF.Log2(Upscaling));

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
        if (input.GBuffer.View.CaptureOf is not null || !_gpu.IsReady(frame, _resolve))
            return null;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        Size size = view.OutputSize;
        TextureDescription history = new("TAA history 1", size.Width, size.Height, GpuFormat.R16G16B16A16Sfloat);
        GpuTexture history1 = _gpu.GetTexture(frame, history);
        GpuTexture history2 = _gpu.GetTexture(frame, history with { Name = "TAA history 2" });
        // The output's picture is also read back, as the HDR screenshot of the view.
        GpuTexture output = _gpu.GetTransientTexture(
            frame,
            history with
            {
                Name = "TAA output",
                Usage = history.Usage | TextureUsages.CopySource,
            }
        );

        // On an even frame the pass writes the first history and reads the second, as Bevy's do.
        (GpuTexture read, GpuTexture write) = view.FrameCount % 2 == 0 ? (history2, history1) : (history1, history2);
        while (_resolvedFrames.Count <= view.Index)
        {
            _resolvedFrames.Add(default);
        }

        // After a frame that did not resolve, the history that the pass reads does not hold the frame before.
        bool hasHistory = !view.IsReset && _resolvedFrames[view.Index].IsFrameBefore(view.FrameCount);
        TaaConstants constants = new()
        {
            ViewTarget = input.Picture.Hdr,
            History = read,
            Motion = gbuffer.Motion,
            Depth = gbuffer.Depth,
            NearestSampler = _gpu.GetSampler(frame, Samplers.NearestClamp),
            LinearSampler = _gpu.GetSampler(frame, Samplers.LinearClamp),
            OutViewTarget = output,
            OutHistory = write,
            Reset = hasHistory ? 0u : 1u,
            Jitter = view.Matrices.Jitter,
            Scale = size.Width / (float)view.Size.Width,
        };
        GpuBuffer buffer = _gpu.GetConstants(frame, "TAA constants", constants);
        if (frame.LacksResource)
            return null;

        graph
            .Compute("TAA", _resolve, new GpuConstants(buffer.Id), DeferredStage.Resolve)
            .Reads(buffer, input.Picture.Hdr, read, gbuffer.Motion, gbuffer.Depth)
            .Writes(output, write)
            .DispatchOver(size.Width, size.Height);
        _resolvedFrames[view.Index] = new LastRun(view.FrameCount);

        return input.Picture with
        {
            Hdr = output,
            Size = size,
        };
    }

    /// <summary>
    /// The jitter of frame <paramref name="index"/> in pixels: Filament's <c>HALTON_23_SCALED</c> pattern, the Halton
    /// sequence (2, 3) less 0.5, which starts again after 8 points for each pixel of the output in a pixel drawn.
    /// </summary>
    private static Vector2 GetJitter(uint index)
    {
        uint phaseCount = Math.Clamp((uint)MathF.Ceiling(8 * Upscaling * Upscaling), 8, 128);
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
