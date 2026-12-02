using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// Bevy's temporal anti-aliasing (<c>bevy_anti_alias/src/taa/mod.rs</c>): the jitter of each frame, and the resolve of
/// each view's lit picture with its history.
/// </summary>
/// <remarks>
/// The jitter step runs once a frame, before the views, and asks them to draw at their full size. The resolve step
/// runs for each view, and keeps two history textures for each view: it reads one and writes the other, in turn each
/// frame. Render thread.
/// </remarks>
public sealed class Renderer : IRenderInto<TemporalJitter>, IRender<TaaInputs, ResolvedPicture>
{
    /// <summary>
    /// Bevy's <c>MipBias</c> default, which a camera with temporal anti-aliasing requires.
    /// </summary>
    private const float MipBias = -1;

    /// <summary>
    /// Bevy's <c>prepare_taa_jitter</c>: the Halton sequence (2, 3) less 0.5, in pixels.
    /// </summary>
    private static readonly Vector2[] _haltonSequence =
    [
        new(0.0f, 0.0f),
        new(0.0f, -0.16666666f),
        new(-0.25f, 0.16666669f),
        new(0.25f, -0.3888889f),
        new(-0.375f, -0.055555552f),
        new(0.125f, 0.2777778f),
        new(-0.125f, -0.2777778f),
        new(0.375f, 0.055555582f),
    ];

    private readonly TemporalAntiAliasingSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _resolve;

    internal Renderer(TemporalAntiAliasingSettings settings, IGraphicsApi gpu, AssetManager assets)
    {
        _settings = settings;
        _gpu = gpu;
        _resolve = PassShaders.GetEntry(assets, "TemporalAntiAliasing/Taa", "taa");
    }

    /// <summary>
    /// The jitter step: Bevy's <c>prepare_taa_jitter</c>, the offset of this frame from the sequence.
    /// </summary>
    /// <remarks>
    /// Bevy's offset moves the picture right and down for a positive offset, as Magic's views apply it.
    /// </remarks>
    public TemporalJitter? Render(in RenderFrame frame, RenderGraph graph) =>
        new TemporalJitter(_haltonSequence[frame.Index % (uint)_haltonSequence.Length], 1, MipBias);

    /// <summary>
    /// The resolve step: Bevy's <c>temporal_anti_alias</c> and <c>prepare_taa_history_textures</c> for one view.
    /// </summary>
    public ResolvedPicture? Render(in RenderFrame frame, RenderGraph graph, in TaaInputs input)
    {
        ForwardView view = input.View;
        Size size = view.Size;
        TextureDescription history = new("TAA history 1", size.Width, size.Height, GpuFormat.R16G16B16A16Sfloat);
        Result<GpuTexture> history1 = _gpu.GetTexture(history, view.Index);
        Result<GpuTexture> history2 = _gpu.GetTexture(history with { Name = "TAA history 2" }, view.Index);
        // The output's picture is also read back, as the HDR screenshot of the view.
        Result<GpuTexture> output = _gpu.GetTransientTexture(
            history with
            {
                Name = "TAA output",
                Usage = history.Usage | TextureUsages.CopySource,
            },
            view.Index
        );
        Result<GpuSampler> nearest = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Nearest,
                Wrap = TextureWrap.Clamp,
                MipFilter = TextureFilter.Nearest,
            }
        );
        Result<GpuSampler> linear = _gpu.GetSampler(
            new SamplerDescription { Wrap = TextureWrap.Clamp, MipFilter = TextureFilter.Nearest }
        );
        Result<GpuBuffer> buffer = _gpu.GetBuffer(
            new BufferDescription("TAA constants", Marshal.SizeOf<TaaConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(history1, history2, output, nearest, linear, buffer);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "Temporal anti-aliasing has no targets", found.Error);

            return null;
        }

        // On an even frame the pass writes the first history and reads the second, as Bevy's do.
        (GpuTexture read, GpuTexture write) =
            view.FrameCount % 2 == 0 ? (history2.Value, history1.Value) : (history1.Value, history2.Value);
        TaaConstants constants = new()
        {
            ViewTarget = input.Lit.Color,
            History = read,
            MotionVectors = view.Motion,
            Depth = view.Depth,
            NearestSampler = nearest.Value,
            LinearSampler = linear.Value,
            OutViewTarget = output.Value,
            OutHistory = write,
            Reset = view.IsReset ? 1u : 0u,
            CountsHistory = _settings.IsHistoryCounted ? 1u : 0u,
        };
        if (!graph.Upload(buffer.Value, [constants]))
        {
            frame.Fail(RenderFailure.Resource, "Temporal anti-aliasing has no constants", "no room to upload.");

            return null;
        }

        graph
            .Compute("TAA", _resolve, new GpuConstants(buffer.Value.Id), ForwardStages.Resolve)
            .Reads(buffer.Value, input.Lit.Color, read, view.Motion, view.Depth)
            .Writes(output.Value, write)
            .DispatchOver(size.Width, size.Height);

        return new ResolvedPicture(output.Value);
    }
}

/// <summary>
/// What the resolve step takes: the view, and its lit picture.
/// </summary>
public readonly record struct TaaInputs(ForwardView View, LitPicture Lit);

/// <summary>
/// The twin of <c>TaaConstants</c> in <c>TemporalAntiAliasing/Taa.slang</c>: the bindings of Bevy's pass.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct TaaConstants
{
    public GpuTexture ViewTarget;
    public GpuTexture History;
    public GpuTexture MotionVectors;
    public GpuTexture Depth;
    public GpuSampler NearestSampler;
    public GpuSampler LinearSampler;
    public GpuTexture OutViewTarget;
    public GpuTexture OutHistory;
    public uint Reset;
    public uint CountsHistory;
}
