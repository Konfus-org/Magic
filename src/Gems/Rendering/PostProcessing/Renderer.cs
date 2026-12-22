using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.PostProcessing;

/// <summary>
/// The post effects of each view, as Bevy's post-process chain: the eye's adaptation, the bloom and the AgX tonemap,
/// from the HDR picture to the picture for the display.
/// </summary>
/// <remarks>
/// <para>
/// The auto exposure meters the picture into a histogram and moves the view's exposure towards its target. The
/// bloom downsamples the picture into a chain of levels and upsamples them back. The tonemap blends the bloom into
/// the picture, applies the exposure and the AgX LUT, and writes the display picture.
/// </para>
/// <para>
/// The exposure of each view lasts across frames, and starts again when the view resets. Render thread.
/// </para>
/// </remarks>
public sealed class Renderer : Disposable, IRender<PostInputs, Picture>
{
    private const string LutPath = "PostProcessing/Luts/AgX-default_contrast.ktx2";

    /// <summary>
    /// The frames between two reads of a view's exposure for the middle grey stat.
    /// </summary>
    private const uint MiddleGreyFrames = 16;

    /// <summary>
    /// The stage of the gem's passes: after the renderer's resolve, and before Core's output.
    /// </summary>
    private static readonly RenderStage _stage = new(170);

    /// <summary>
    /// The modules of the camera effects that set the bloom and the eye's adaptation.
    /// </summary>
    private readonly AssetHandle<Shader> _bloomEffect;

    private readonly AssetHandle<Shader> _autoExposureEffect;

    private readonly GpuMaterials _materials;

    private readonly ShaderEntry _histogram;

    private readonly ShaderEntry _average;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsample;

    private readonly ShaderEntry _upsample;

    private readonly ShaderEntry _tonemap;

    /// <summary>
    /// The module of the pass that runs a pixel effect.
    /// </summary>
    private readonly AssetHandle<Shader> _pixelEffect;

    /// <summary>
    /// The entry of the pixel effect pass for each effect's struct, and the line of the failure banner for an effect
    /// whose shader did not build.
    /// </summary>
    private readonly Dictionary<ShaderTypeArgument, (ShaderEntry Entry, string Failure)> _pixelEffectEntries = [];

    /// <summary>
    /// The rows of the pixel effect passes of the view in work.
    /// </summary>
    private readonly List<PixelEffectConstants> _pixelEffectRows = [];

    /// <summary>
    /// The entry of each row of <see cref="_pixelEffectRows"/>.
    /// </summary>
    private readonly List<ShaderEntry> _pixelEffectPasses = [];

    /// <summary>
    /// What the gem holds for the middle grey stat of each view, by the view's index.
    /// </summary>
    private readonly List<ViewExposure> _exposures = [];

    /// <summary>
    /// The 3D look-up table of the tonemap, as Bevy's <c>TonemappingLuts</c> hold it. The tonemap reads it at the
    /// log-encoded colour and gets the colour for the display, linear.
    /// </summary>
    private readonly GpuLookupTable _lut;

    /// <summary>
    /// The light in nits that the adaptation of each view shows as middle grey, as last read back, by the view's index.
    /// </summary>
    private readonly ConcurrentDictionary<int, double> _middleGreys = [];

    private readonly Meter _meter = new("Magic.Gems.PostProcessing");

    internal Renderer(Assets assets, GpuMaterials materials)
    {
        _materials = materials;
        _histogram = ShaderEntry.Create(assets, "PostProcessing/AutoExposure", "ComputeHistogram");
        _average = ShaderEntry.Create(assets, "PostProcessing/AutoExposure", "ComputeAverage");
        _downsampleFirst = ShaderEntry.Create(assets, "PostProcessing/Bloom", "DownsampleFirst");
        _downsample = ShaderEntry.Create(assets, "PostProcessing/Bloom", "Downsample");
        _upsample = ShaderEntry.Create(assets, "PostProcessing/Bloom", "Upsample");
        _tonemap = ShaderEntry.Create(assets, "PostProcessing/Tonemapping", "Tonemap");
        _pixelEffect = assets.Find<Shader>("PostProcessing/PixelEffect.slang");
        _bloomEffect = assets.Find<Shader>("PostProcessing/BloomEffect.slang");
        _autoExposureEffect = assets.Find<Shader>("PostProcessing/AutoExposureEffect.slang");
        _lut = new GpuLookupTable(
            assets,
            LutPath,
            PostProcessingResources.TonemappingLut,
            "The tonemap's LUT did not load"
        );

        // A view has no value before its first read.
        _meter.CreateObservableGauge(
            "magic.gems.post_processing.middle_grey",
            () =>
                _middleGreys.Select(view => new Measurement<double>(
                    view.Value,
                    new KeyValuePair<string, object?>("magic.gems.post_processing.view", $"view {view.Key}")
                )),
            "nit",
            "The light that the eye adaptation of each view shows as middle grey."
        );
        Track(_meter);
    }

    public Picture? Render(in RenderFrame frame, RenderGraph graph, in PostInputs input)
    {
        // Until the LUT and the shaders are ready, Core's output shows the lit picture. A capture view keeps its light,
        // which the gem that asked for it reads.
        if (input.View.View.CaptureOf is not null || _lut.Get(frame, graph) is not { } lut)
            return null;

        // Each effect whose shaders failed is left out with a line of its own, and the others run.
        GpuState exposureState = graph.GetState(_histogram, _average);
        GpuState bloomState = graph.GetState(_downsampleFirst, _downsample, _upsample);
        GpuState tonemapState = graph.GetState(_tonemap);
        if (exposureState == GpuState.Loading || bloomState == GpuState.Loading || tonemapState == GpuState.Loading)
            return null;

        if (exposureState == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "Auto exposure is not applied", "its shaders did not build.");

        if (bloomState == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "Bloom is not drawn", "its shaders did not build.");

        if (tonemapState == GpuState.Failed)
        {
            frame.Fail(RenderFailure.Shader, "The tonemap is not applied", "its shader did not build.");

            return null;
        }

        // The passes of the view: the auto exposure, the bloom and the tonemap. Without the auto exposure, the exposure
        // stays at its first value. Without the bloom, the tonemap adds none.
        // A display picture that another gem made stays: a debug view of data shows as it is, so the bloom and the
        // tonemap do not run. The eye still adapts, so the exposure is right when the debug view ends.
        bool isTonemapped = input.Picture.Display is null;
        bool hasExposure = exposureState == GpuState.Ready;
        bool hasBloom = bloomState == GpuState.Ready && isTonemapped;
        CameraView camera = input.View;
        RenderView view = camera.View;
        int index = view.Index;
        if (
            !TryGetDefaults(frame, _bloomEffect, out BloomEffect bloomDefaults)
            || !TryGetDefaults(frame, _autoExposureEffect, out AutoExposureEffect eyeDefaults)
        )
            return null;

        BloomEffect bloomValues = Blend(camera, _bloomEffect, bloomDefaults);
        AutoExposureEffect eye = Blend(camera, _autoExposureEffect, eyeDefaults);

        GpuTexture source = input.Picture.Hdr;
        Size sourceSize = input.Picture.Size;
        if (!TryRecordPixelEffects(graph, frame, camera, sourceSize, ref source))
            return null;

        (Size bloomSize, int bloomLevels) = Bloom.GetTextureSize(sourceSize);

        // The resources: the sampler is the frame's, the rest each view's own.
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        Kept<GpuTexture> keptCompensation = graph.GetKept(
            frame,
            new TextureDescription(
                PostProcessingResources.ExposureCompensation,
                AutoExposure.LutSize,
                1,
                GpuFormat.R8Unorm,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            )
        );
        GpuTexture compensation = keptCompensation.Resource;
        GpuTexture bloom = hasBloom
            ? graph.GetTexture(
                frame,
                new TextureDescription(
                    PostProcessingResources.Bloom,
                    bloomSize.Width,
                    bloomSize.Height,
                    GpuFormat.R16G16B16A16Sfloat,
                    Levels: bloomLevels
                )
            )
            : GpuTexture.None;
        GpuTexture display = isTonemapped
            ? graph.GetTexture(
                frame,
                new TextureDescription(
                    PostProcessingResources.DisplayPicture,
                    view.OutputSize.Width,
                    view.OutputSize.Height,
                    GpuFormat.R16G16B16A16Sfloat
                )
            )
            : GpuTexture.None;
        // The histogram of the view: the average pass of each frame empties it for the next frame's histogram, as
        // Bevy's does, so it lasts across frames.
        Kept<GpuBuffer> keptHistogram = graph.GetKept(
            frame,
            new BufferDescription(PostProcessingResources.Histogram, AutoExposure.HistogramBinCount * sizeof(uint))
        );
        GpuBuffer histogram = keptHistogram.Resource;

        // The exposure of the view in stops: one float, which lasts across frames and is read back for the middle
        // grey stat.
        Kept<GpuBuffer> keptExposure = graph.GetKept(
            frame,
            new BufferDescription(
                PostProcessingResources.Exposure,
                sizeof(float),
                BufferUsages.Storage | BufferUsages.Readback
            )
        );
        GpuBuffer exposure = keptExposure.Resource;

        // The constants and the data that each frame sends.
        AutoExposureConstants exposureRow = AutoExposure.CreateConstants(eye) with
        {
            Color = source.Id,
            Compensation = compensation.Id,
            Histogram = histogram.Id,
            Exposure = exposure.Id,
            DeltaTime = (float)frame.AppDeltaSec,
        };
        BloomConstants bloomRow = new()
        {
            Source = source.Id,
            Bloom = bloom.Id,
            Sampler = sampler.Id,
            ThresholdPrecomputations = Bloom.GetThresholdPrecomputations(bloomValues),
            Exposure = exposure.Id,
        };
        float bloomConstant = hasBloom ? Bloom.ComputeBlendFactor(bloomValues, 0, bloomLevels - 1) : 0;
        TonemappingConstants tonemapRow = new()
        {
            Source = source.Id,
            Sampler = sampler.Id,
            Bloom = bloom.Id,
            Exposure = exposure.Id,
            Lut = lut.Id,
            Display = display.Id,
            BloomConstant = bloomConstant,
        };
        GpuBuffer exposureConstants = graph.GetConstants(
            frame,
            PostProcessingResources.AutoExposureConstants,
            exposureRow
        );
        GpuBuffer bloomConstants = graph.GetConstants(frame, PostProcessingResources.BloomConstants, bloomRow);
        GpuBuffer tonemapConstants = graph.GetConstants(
            frame,
            PostProcessingResources.TonemappingConstants,
            tonemapRow
        );
        if (frame.LacksResource)
            return null;

        // The table never changes, so its texels go to the GPU only while the texture is stale.
        if (keptCompensation.IsStale && !graph.Upload(compensation, AutoExposure.CompensationLut))
            return null;

        // The exposure goes on from the frames before while its buffer holds what the passes wrote. A view without
        // that, such as a new view or a view after a flush, takes the exposure of its own first frames, from Bevy's
        // initial state.
        if (keptExposure.IsStale || !hasExposure)
        {
            graph.Upload(exposure, [AutoExposure.GetInitialState(eye)]);
            if (frame.LacksResource)
                return null;
        }

        // A histogram that the average of the frame before did not empty, such as a new one, starts empty.
        if (keptHistogram.IsStale || keptExposure.IsStale || !hasExposure)
            graph.Clear(histogram);

        // The auto exposure: the histogram of the source, then its average into the exposure.
        if (hasExposure)
        {
            GpuConstants exposureHeader = new(exposureConstants.Id);
            graph
                .Compute("Auto exposure histogram", _histogram, exposureHeader, _stage)
                .Reads(exposureConstants, source)
                .Writes(histogram)
                .DispatchOver(sourceSize.Width, sourceSize.Height);
            graph
                .Compute("Auto exposure average", _average, exposureHeader, _stage)
                .Reads(exposureConstants, compensation)
                .Writes(histogram, exposure)
                .Dispatch(1);
        }

        if (view.FrameCount % MiddleGreyFrames == 0)
        {
            while (_exposures.Count <= index)
            {
                _exposures.Add(new ViewExposure());
            }

            ViewExposure read = _exposures[index];
            read.LastFrame = view.FrameCount;

            // A view that no longer draws shows no middle grey.
            for (int i = 0; i < _exposures.Count; i++)
            {
                if (view.FrameCount - _exposures[i].LastFrame > MiddleGreyFrames)
                    _middleGreys.TryRemove(i, out _);
            }

            if (!Volatile.Read(ref read.IsReading))
            {
                Volatile.Write(ref read.IsReading, true);
                graph.ReadBack(exposure, _stage);
                ReadMiddleGreyAsync(graph, exposure, view.Exposure, index, read).FireAndForget();
            }
        }

        // The bloom: the source into level 0, each level into the next, then each level back into the one above.
        if (hasBloom)
        {
            graph
                .Compute("Bloom downsample first", _downsampleFirst, new GpuConstants(bloomConstants.Id), _stage)
                .Reads(bloomConstants, source, exposure)
                .Writes(bloom, 0)
                .DispatchOver(bloomSize.Width, bloomSize.Height);
            for (int level = 1; level < bloomLevels; level++)
            {
                Size levelSize = GetLevelSize(bloomSize, level);
                GpuConstants header = new(bloomConstants.Id, (uint)level);
                graph
                    .Compute("Bloom downsample", _downsample, header, _stage)
                    .Reads(bloomConstants)
                    .Reads(bloom, level - 1)
                    .Writes(bloom, level)
                    .DispatchOver(levelSize.Width, levelSize.Height);
            }

            for (int mip = bloomLevels - 1; mip >= 1; mip--)
            {
                float constant = Bloom.ComputeBlendFactor(bloomValues, mip, bloomLevels - 1);
                Size levelSize = GetLevelSize(bloomSize, mip - 1);
                GpuConstants header = new(
                    bloomConstants.Id,
                    (uint)(mip - 1),
                    BitConverter.SingleToUInt32Bits(constant)
                );
                graph
                    .Compute("Bloom upsample", _upsample, header, _stage)
                    .Reads(bloomConstants)
                    .Reads(bloom, mip)
                    .Writes(bloom, mip - 1)
                    .DispatchOver(levelSize.Width, levelSize.Height);
            }
        }

        if (!isTonemapped)
            return input.Picture;

        // The tonemap, with the bloom's last upsample.
        graph
            .Compute("Tonemap", _tonemap, new GpuConstants(tonemapConstants.Id), _stage)
            .Reads(tonemapConstants, source, exposure, lut)
            .Reads(hasBloom ? [bloom] : [])
            .Writes(display)
            .DispatchOver(view.OutputSize.Width, view.OutputSize.Height);

        return input.Picture with
        {
            Display = display,
        };
    }

    /// <summary>
    /// The values <paramref name="defaults"/>, each moved towards the value of the camera effect
    /// <paramref name="effect"/> by its weight at the camera of <paramref name="camera"/>. <typeparamref name="T"/>
    /// holds only floats.
    /// </summary>
    private static T Blend<T>(CameraView camera, AssetHandle<Shader> effect, T defaults)
        where T : unmanaged
    {
        if (!camera.CameraEffects.TryGet(effect, out T values, out float weight))
            return defaults;

        Span<float> blended = MemoryMarshal.Cast<T, float>(new Span<T>(ref defaults));
        ReadOnlySpan<float> target = MemoryMarshal.Cast<T, float>(new ReadOnlySpan<T>(in values));
        for (int i = 0; i < blended.Length; i++)
        {
            blended[i] = float.Lerp(blended[i], target[i], weight);
        }

        return defaults;
    }

    private static Size GetLevelSize(Size size, int level) =>
        new(Math.Max(size.Width >> level, 1), Math.Max(size.Height >> level, 1));

    /// <summary>
    /// Gets the values of the camera effect <paramref name="effect"/> where no volume sets them: the initializers of
    /// its struct, as <see cref="GpuMaterials.GetDefaultParams"/> reads them. False while they load, or when the
    /// shader failed.
    /// </summary>
    private bool TryGetDefaults<T>(in RenderFrame frame, AssetHandle<Shader> effect, out T defaults)
        where T : unmanaged
    {
        defaults = default;
        GpuState state = _materials.GetDefaultParams(effect, out ReadOnlySpan<byte> bytes);
        if (state == GpuState.Loading)
            return false;

        if (state == GpuState.Ready && bytes.Length >= Unsafe.SizeOf<T>())
        {
            defaults = MemoryMarshal.Read<T>(bytes);

            return true;
        }

        frame.Fail(RenderFailure.Shader, "The post-processing is not applied", "a camera effect did not build.");

        return false;
    }

    /// <summary>
    /// Records a pass for each pixel effect of <paramref name="camera"/>, each on the picture that the one before
    /// wrote. <paramref name="picture"/> is the picture that the first pass reads, and then the last picture: the
    /// same one when the view has no effect. An effect whose shader is not built is left out.
    /// </summary>
    /// <returns>False when the step stops, because an ask of the step failed.</returns>
    private bool TryRecordPixelEffects(
        RenderGraph graph,
        in RenderFrame frame,
        CameraView camera,
        Size sourceSize,
        ref GpuTexture picture
    )
    {
        _pixelEffectRows.Clear();
        _pixelEffectPasses.Clear();
        foreach (CameraEffect effect in camera.CameraEffects.Effects)
        {
            // A camera effect has params and no code: only a pixel effect has a pass.
            if (!effect.IsPixel)
                continue;

            if (!_pixelEffectEntries.TryGetValue(effect.Shader, out (ShaderEntry Entry, string Failure) pass))
            {
                pass = (
                    new ShaderEntry
                    {
                        Module = _pixelEffect,
                        Name = "ApplyPixelEffect",
                        Stage = ShaderStage.Compute,
                        TypeArguments = [effect.Shader],
                    },
                    $"The pixel effect {effect.Shader.Type} is not applied"
                );
                _pixelEffectEntries[effect.Shader] = pass;
            }

            GpuState state = graph.GetState(pass.Entry);
            if (state == GpuState.Failed)
                frame.Fail(RenderFailure.Shader, pass.Failure, "its shader did not build.");

            if (state != GpuState.Ready)
                continue;

            _pixelEffectPasses.Add(pass.Entry);
            _pixelEffectRows.Add(
                new PixelEffectConstants
                {
                    Params = camera.CameraEffects.Params.Id,
                    ParamsOffset = effect.ParamsOffset,
                    Weight = effect.Weight,
                }
            );
        }

        if (_pixelEffectRows.Count == 0)
            return true;

        // Two pictures in turn: each pass reads the one that the pass before wrote.
        TextureDescription description = new(
            PostProcessingResources.PixelEffectsA,
            sourceSize.Width,
            sourceSize.Height,
            GpuFormat.R16G16B16A16Sfloat
        );
        ReadOnlySpan<GpuTexture> pictures =
        [
            graph.GetTexture(frame, description),
            graph.GetTexture(frame, description with { Id = PostProcessingResources.PixelEffectsB }),
        ];
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        Span<PixelEffectConstants> rows = CollectionsMarshal.AsSpan(_pixelEffectRows);
        GpuTexture read = picture;
        for (int i = 0; i < rows.Length; i++)
        {
            GpuTexture written = pictures[i % 2];
            rows[i] = rows[i] with { Source = read.Id, Sampler = sampler.Id, Destination = written.Id };
            read = written;
        }

        GpuBuffer constants = graph.GetRows(frame, PostProcessingResources.PixelEffectConstants, rows);
        if (frame.LacksResource)
            return false;

        read = picture;
        for (int i = 0; i < rows.Length; i++)
        {
            GpuTexture written = pictures[i % 2];
            graph
                .Compute("Pixel effect", _pixelEffectPasses[i], new GpuConstants(constants.Id, (uint)i), _stage)
                .Reads(constants, read)
                .Reads(camera.CameraEffects.Params)
                .Writes(written)
                .DispatchOver(sourceSize.Width, sourceSize.Height);
            read = written;
        }

        picture = read;

        return true;
    }

    /// <summary>
    /// Reads the exposure of the view <paramref name="view"/> in stops back, and keeps the light that it shows as
    /// middle grey: 0.18 after the camera's exposure and those stops.
    /// </summary>
    private async Task ReadMiddleGreyAsync(
        RenderGraph graph,
        GpuBuffer exposure,
        float cameraExposure,
        int view,
        ViewExposure kept
    )
    {
        try
        {
            Result<ReadOnlyMemory<byte>> read = await graph
                .ReadBackAsync(exposure, 0, sizeof(float), CancellationToken.None)
                .ConfigureAwait(false);
            if (read.Ok)
            {
                float stops = MemoryMarshal.Read<float>(read.Value.Span);
                _middleGreys[view] = 0.18 / Math.Max(cameraExposure * Math.Pow(2, stops), 1e-30);
            }
        }
        finally
        {
            Volatile.Write(ref kept.IsReading, false);
        }
    }

    /// <summary>
    /// What the gem holds for the middle grey stat of one view: the state of the reads of its exposure.
    /// </summary>
    private sealed class ViewExposure
    {
        /// <summary>
        /// The world's frame of the last turn to read the view's exposure.
        /// </summary>
        public uint LastFrame;

        /// <summary>
        /// Whether a read of the exposure is not done yet. The render thread sets it and the thread that ends the read
        /// clears it, so each of them reads and writes it with <see cref="Volatile"/>.
        /// </summary>
        public bool IsReading;
    }
}

/// <summary>
/// What the post effects take for each view: the view and its picture.
/// </summary>
public readonly record struct PostInputs(CameraView View, Picture Picture);
