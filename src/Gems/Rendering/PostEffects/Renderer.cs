using System.Collections.Concurrent;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.PostEffects;

/// <summary>
/// What the post effects take for each view: the view, its lit picture, and the picture of a temporal gem when one made
/// it.
/// </summary>
public readonly record struct PostInputs(CameraView View, LitPicture Lit, ResolvedPicture? Resolved);

/// <summary>
/// What the adaptation step takes for each view: the view.
/// </summary>
public readonly record struct AdaptationInputs(CameraView View);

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
public sealed class Renderer : IRender<AdaptationInputs, AdaptedExposure>, IRender<PostInputs, DisplayPicture>
{
    private const string LutPath = "Luts/AgX-default_contrast.ktx2";

    /// <summary>
    /// The frames between two reads of the first view's exposure for the middle grey stat.
    /// </summary>
    private const uint MiddleGreyFrames = 16;

    /// <summary>
    /// Eigengrau, #16161D, in the encoding of the tonemap pass: the darkest colour of the display.
    /// </summary>
    private static readonly Vector3 _eigengrau = new(
        EncodeForTonemap(0x16),
        EncodeForTonemap(0x16),
        EncodeForTonemap(0x1D)
    );

    /// <summary>
    /// The bloom's values where no volume sets them: the defaults of <c>PostEffects/BloomEffect.slang</c>, Bevy's
    /// <c>Bloom::OLD_SCHOOL</c>.
    /// </summary>
    private static readonly GpuBloomEffect _bloom = new()
    {
        Intensity = 0.05f,
        LowFrequencyBoost = 0.7f,
        LowFrequencyBoostCurvature = 0.95f,
        HighPassFrequency = 1,
        Threshold = 0.6f,
        ThresholdSoftness = 0.2f,
    };

    /// <summary>
    /// The eye's values where no volume sets them: the defaults of <c>PostEffects/AutoExposureEffect.slang</c>, Bevy's
    /// <c>AutoExposure::default()</c>.
    /// </summary>
    private static readonly GpuAutoExposureEffect _eye = new()
    {
        MinEv = -8,
        MaxEv = 8,
        FilterLow = 0.1f,
        FilterHigh = 0.9f,
        SpeedBrighten = 3,
        SpeedDarken = 1,
        TransitionDistance = 1.5f,
    };

    /// <summary>
    /// The modules of the camera effects that set the bloom and the eye's adaptation.
    /// </summary>
    private readonly Handle<Shader> _bloomEffect;

    private readonly Handle<Shader> _autoExposureEffect;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _histogram;

    private readonly ShaderEntry _average;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsample;

    private readonly ShaderEntry _upsample;

    private readonly ShaderEntry _tonemap;

    /// <summary>
    /// The module of the pass that runs a pixel effect.
    /// </summary>
    private readonly Handle<Shader> _pixelEffect;

    /// <summary>
    /// The entry of the pixel effect pass for each effect's struct.
    /// </summary>
    private readonly Dictionary<ShaderTypeArgument, ShaderEntry> _pixelEffectEntries = [];

    /// <summary>
    /// The rows of the pixel effect passes of the view in work.
    /// </summary>
    private readonly List<PixelEffectConstants> _pixelEffectRows = [];

    /// <summary>
    /// The entry of each row of <see cref="_pixelEffectRows"/>.
    /// </summary>
    private readonly List<ShaderEntry> _pixelEffectPasses = [];

    private readonly ConcurrentQueue<Result<TonemappingLut>> _loadedLut = new();

    /// <summary>
    /// The compensation curve's table, written each frame.
    /// </summary>
    private readonly byte[] _compensation = new byte[AutoExposure.LutSize];

    /// <summary>
    /// The frame that each view, by its index, last recorded its passes in: a view whose last frame did not record
    /// them has no exposure to go on from.
    /// </summary>
    private readonly List<uint> _recordedFrames = [];

    /// <summary>
    /// The LUT, or why it did not load; null while it loads.
    /// </summary>
    private Result<TonemappingLut>? _lut;

    /// <summary>
    /// The LUT's texels that wait to be copied to the GPU; empty once they are there.
    /// </summary>
    private ReadOnlyMemory<byte> _lutToSend;

    /// <summary>
    /// The light in nits that the first view's adaptation shows as middle grey, as last read back; 0 before the first
    /// read.
    /// </summary>
    private double _middleGrey;

    private bool _isReadingMiddleGrey;

    internal Renderer(IGraphicsApi gpu, Assets assets)
    {
        _gpu = gpu;
        _histogram = PassShaders.GetEntry(assets, "PostEffects/AutoExposure", "ComputeHistogram");
        _average = PassShaders.GetEntry(assets, "PostEffects/AutoExposure", "ComputeAverage");
        _downsampleFirst = PassShaders.GetEntry(assets, "PostEffects/Bloom", "DownsampleFirst");
        _downsample = PassShaders.GetEntry(assets, "PostEffects/Bloom", "Downsample");
        _upsample = PassShaders.GetEntry(assets, "PostEffects/Bloom", "Upsample");
        _tonemap = PassShaders.GetEntry(assets, "PostEffects/Tonemapping", "Tonemap");
        _pixelEffect = assets.Find<Shader>("Shaders/PostEffects/PixelEffect.slang");
        _bloomEffect = assets.Find<Shader>("Shaders/PostEffects/BloomEffect.slang");
        _autoExposureEffect = assets.Find<Shader>("Shaders/PostEffects/AutoExposureEffect.slang");
        LoadLutAsync(assets).FireAndForget();
    }

    /// <summary>
    /// The light in nits that the first view's eye adaptation shows as middle grey, as last read back; 0 before the
    /// first read. Any thread.
    /// </summary>
    internal double MiddleGrey => Volatile.Read(ref _middleGrey);

    /// <summary>
    /// The adaptation step: the view's exposure buffer, as the frame before left it, for the shading of this frame. A
    /// view with no history starts from Bevy's initial state.
    /// </summary>
    public AdaptedExposure? Render(in RenderFrame frame, RenderGraph graph, in AdaptationInputs input)
    {
        CameraView camera = input.View;
        RenderView view = camera.View;
        Result<GpuBuffer> exposure = GetExposureBuffer(view.Index);
        if (!exposure.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The eye's adaptation is not read", exposure.Error);

            return null;
        }

        if (
            !HasHistory(view)
            && !graph.Upload(exposure.Value, [AutoExposure.GetInitialState(GetViewValues(camera).Eye)])
        )
        {
            frame.FailUpload("The eye's adaptation is not read");

            return null;
        }

        return new AdaptedExposure(exposure.Value);
    }

    public DisplayPicture? Render(in RenderFrame frame, RenderGraph graph, in PostInputs input)
    {
        while (_loadedLut.TryDequeue(out Result<TonemappingLut> loaded))
        {
            _lut = loaded;
            _lutToSend = loaded.Ok ? loaded.Value.Texels : default;
        }

        // Until the LUT and the shaders are ready, Core's output shows the lit picture.
        if (_lut is not { } lut)
            return null;

        if (!lut.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The tonemap's LUT did not load", lut.Error);

            return null;
        }

        // Each effect whose shaders failed is left out with a line of its own, and the others run.
        GpuState exposureState = _gpu.GetState(_histogram, _average);
        GpuState bloomState = _gpu.GetState(_downsampleFirst, _downsample, _upsample);
        GpuState tonemapState = _gpu.GetState(_tonemap);
        if (exposureState == GpuState.Loading || bloomState == GpuState.Loading || tonemapState == GpuState.Loading)
            return null;

        if (exposureState == GpuState.Failed)
            frame.Fail(RenderFailure.PostEffect, "Auto exposure is not applied", "its shaders did not build.");

        if (bloomState == GpuState.Failed)
            frame.Fail(RenderFailure.PostEffect, "Bloom is not drawn", "its shaders did not build.");

        if (tonemapState == GpuState.Failed)
        {
            frame.Fail(RenderFailure.PostEffect, "The tonemap is not applied", "its shader did not build.");

            return null;
        }

        Result<GpuTexture> display = Record(
            graph,
            frame,
            input,
            lut.Value,
            exposureState == GpuState.Ready,
            bloomState == GpuState.Ready
        );
        if (!display.Ok)
        {
            frame.Fail(RenderFailure.Pass, "The post effects are not drawn", display.Error);

            return null;
        }

        return new DisplayPicture(display.Value);
    }

    /// <summary>
    /// A byte of an sRGB colour (IEC 61966-2-1) as the tonemap pass encodes it, with a power of 1 / 2.2.
    /// </summary>
    private static float EncodeForTonemap(byte srgb)
    {
        float encoded = srgb / 255f;
        float linear = encoded <= 0.04045f ? encoded / 12.92f : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);

        return MathF.Pow(linear, 1 / 2.2f);
    }

    private static Size GetLevelSize(Size size, int level) =>
        new(Math.Max(size.Width >> level, 1), Math.Max(size.Height >> level, 1));

    /// <summary>
    /// Records the passes of one view: the auto exposure, the bloom and the tonemap. It returns the display picture.
    /// Without the auto exposure, the exposure stays at its first value. Without the bloom, the tonemap adds none.
    /// </summary>
    private Result<GpuTexture> Record(
        RenderGraph graph,
        in RenderFrame frame,
        in PostInputs input,
        TonemappingLut asset,
        bool hasExposure,
        bool hasBloom
    )
    {
        RenderStage stage = RenderStage.PostEffects;
        CameraView camera = input.View;
        RenderView view = camera.View;
        int index = view.Index;
        (GpuBloomEffect bloomValues, GpuAutoExposureEffect eye) = GetViewValues(camera);

        // The source: the temporal gem's picture at the output size, else the lit picture at the view's size.
        GpuTexture source = input.Resolved?.Color ?? input.Lit.Color;
        Size sourceSize = input.Resolved is null ? view.Size : view.OutputSize;
        Result<GpuTexture> afterEffects = RecordPixelEffects(graph, frame, camera, source, sourceSize);
        if (!afterEffects.Ok)
            return afterEffects;

        source = afterEffects.Value;
        (Size bloomSize, int bloomLevels) = Bloom.GetTextureSize(sourceSize);

        // The resources: the LUT and the sampler are the frame's, the rest each view's own.
        Result<GpuTexture> lut = _gpu.GetTexture(
            new TextureDescription(
                "Tonemapping LUT",
                asset.Size,
                asset.Size,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            )
            {
                Kind = TextureKind.Texture3D,
                Depth = asset.Size,
            }
        );
        Result<GpuSampler> sampler = _gpu.GetSampler(Samplers.TrilinearClamp);
        Result<GpuTexture> compensation = _gpu.GetTexture(
            new TextureDescription(
                "Exposure compensation",
                AutoExposure.LutSize,
                1,
                GpuFormat.R8Unorm,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            ),
            index
        );
        Result<GpuTexture> bloom = _gpu.GetTransientTexture(
            new TextureDescription(
                "Bloom",
                bloomSize.Width,
                bloomSize.Height,
                GpuFormat.R16G16B16A16Sfloat,
                Levels: bloomLevels
            ),
            index
        );
        Result<GpuTexture> display = _gpu.GetTransientTexture(
            new TextureDescription(
                "Display picture",
                view.OutputSize.Width,
                view.OutputSize.Height,
                GpuFormat.R16G16B16A16Sfloat
            ),
            index
        );
        Result<GpuBuffer> histogram = _gpu.GetBuffer(
            new BufferDescription("Histogram", AutoExposure.HistogramBinCount * sizeof(uint)),
            index
        );
        Result<GpuBuffer> exposure = GetExposureBuffer(index);
        Result<GpuBuffer> exposureConstants = _gpu.GetBuffer(
            new BufferDescription("Auto exposure constants", Marshal.SizeOf<AutoExposureConstants>()),
            index
        );
        Result<GpuBuffer> bloomConstants = _gpu.GetBuffer(
            new BufferDescription("Bloom constants", Marshal.SizeOf<BloomConstants>()),
            index
        );
        Result<GpuBuffer> tonemapConstants = _gpu.GetBuffer(
            new BufferDescription("Tonemapping constants", Marshal.SizeOf<TonemappingConstants>()),
            index
        );
        Result found = Result.FindFailure(
            lut,
            sampler,
            compensation,
            bloom,
            display,
            histogram,
            exposure,
            exposureConstants,
            bloomConstants,
            tonemapConstants
        );
        if (!found.Ok)
            return Result.Failure(found.Error);

        // The constants and the data that each frame sends.
        AutoExposureConstants exposureRow = AutoExposure.CreateConstants(eye, _compensation) with
        {
            Color = source.Id,
            Compensation = compensation.Value.Id,
            Histogram = histogram.Value.Id,
            Exposure = exposure.Value.Id,
            DeltaTime = (float)frame.AppDeltaSec,
        };
        BloomConstants bloomRow = new()
        {
            Source = source.Id,
            Bloom = bloom.Value.Id,
            Sampler = sampler.Value.Id,
            ThresholdPrecomputations = Bloom.GetThresholdPrecomputations(bloomValues),
            Exposure = exposure.Value.Id,
        };
        float bloomConstant = hasBloom ? Bloom.ComputeBlendFactor(bloomValues, 0, bloomLevels - 1) : 0;
        TonemappingConstants tonemapRow = new()
        {
            Source = source.Id,
            Sampler = sampler.Value.Id,
            Bloom = bloom.Value.Id,
            Exposure = exposure.Value.Id,
            Lut = lut.Value.Id,
            Display = display.Value.Id,
            BloomConstant = bloomConstant,
            Black = _eigengrau,
        };
        bool isSent =
            graph.Upload(exposureConstants.Value, [exposureRow])
            && graph.Upload(bloomConstants.Value, [bloomRow])
            && graph.Upload(tonemapConstants.Value, [tonemapRow])
            && graph.Upload(compensation.Value, _compensation);
        if (!isSent)
            return Result.Failure("the upload ring has no room for the post effects' constants.");

        if (!_lutToSend.IsEmpty)
        {
            if (!graph.Upload(lut.Value, _lutToSend.Span))
                return Result.Failure("the upload ring has no room for the tonemap's LUT.");

            _lutToSend = default;
        }

        // A view without history takes the exposure of its own first frames, from Bevy's initial state.
        while (_recordedFrames.Count <= index)
        {
            _recordedFrames.Add(0);
        }

        if (!HasHistory(view) || !hasExposure)
        {
            if (!graph.Upload(exposure.Value, [AutoExposure.GetInitialState(eye)]))
                return Result.Failure("the upload ring has no room for the exposure.");

            graph.Clear(histogram.Value);
        }

        _recordedFrames[index] = view.FrameCount;

        if (hasExposure)
            RecordExposure(
                graph,
                stage,
                source,
                sourceSize,
                exposureConstants.Value,
                compensation.Value,
                histogram.Value,
                exposure.Value
            );

        if (index == 0 && view.FrameCount % MiddleGreyFrames == 0 && !_isReadingMiddleGrey)
        {
            _isReadingMiddleGrey = true;
            graph.ReadBack(exposure.Value, stage);
            ReadMiddleGreyAsync(exposure.Value, view.Exposure).FireAndForget();
        }

        if (hasBloom)
            RecordBloom(
                graph,
                stage,
                source,
                exposure.Value,
                bloom.Value,
                bloomSize,
                bloomLevels,
                bloomConstants.Value,
                bloomValues
            );

        // The tonemap, with the bloom's last upsample.
        graph
            .Compute("Tonemap", _tonemap, new GpuConstants(tonemapConstants.Value.Id), stage)
            .Reads(source, exposure.Value, lut.Value)
            .Reads(hasBloom ? [bloom.Value] : [])
            .Writes(display.Value)
            .DispatchOver(view.OutputSize.Width, view.OutputSize.Height);

        return display;
    }

    /// <summary>
    /// Gets the bloom's and the eye's values for <paramref name="camera"/>: the defaults, each moved towards the value
    /// of a camera effect by its weight at the view's camera.
    /// </summary>
    private (GpuBloomEffect Bloom, GpuAutoExposureEffect Eye) GetViewValues(CameraView camera)
    {
        GpuBloomEffect bloomValues = _bloom;
        if (camera.CameraEffects.TryGet(_bloomEffect, out GpuBloomEffect bloom, out float weight))
        {
            bloomValues = new GpuBloomEffect
            {
                Intensity = float.Lerp(bloomValues.Intensity, bloom.Intensity, weight),
                LowFrequencyBoost = float.Lerp(bloomValues.LowFrequencyBoost, bloom.LowFrequencyBoost, weight),
                LowFrequencyBoostCurvature = float.Lerp(
                    bloomValues.LowFrequencyBoostCurvature,
                    bloom.LowFrequencyBoostCurvature,
                    weight
                ),
                HighPassFrequency = float.Lerp(bloomValues.HighPassFrequency, bloom.HighPassFrequency, weight),
                Threshold = float.Lerp(bloomValues.Threshold, bloom.Threshold, weight),
                ThresholdSoftness = float.Lerp(bloomValues.ThresholdSoftness, bloom.ThresholdSoftness, weight),
            };
        }

        GpuAutoExposureEffect eyeValues = _eye;
        if (camera.CameraEffects.TryGet(_autoExposureEffect, out GpuAutoExposureEffect eye, out weight))
        {
            eyeValues = new GpuAutoExposureEffect
            {
                MinEv = float.Lerp(eyeValues.MinEv, eye.MinEv, weight),
                MaxEv = float.Lerp(eyeValues.MaxEv, eye.MaxEv, weight),
                FilterLow = float.Lerp(eyeValues.FilterLow, eye.FilterLow, weight),
                FilterHigh = float.Lerp(eyeValues.FilterHigh, eye.FilterHigh, weight),
                SpeedBrighten = float.Lerp(eyeValues.SpeedBrighten, eye.SpeedBrighten, weight),
                SpeedDarken = float.Lerp(eyeValues.SpeedDarken, eye.SpeedDarken, weight),
                TransitionDistance = float.Lerp(eyeValues.TransitionDistance, eye.TransitionDistance, weight),
            };
        }

        return (bloomValues, eyeValues);
    }

    /// <summary>
    /// Records a pass for each pixel effect of <paramref name="camera"/>, each on the picture that the one before
    /// wrote, and returns the last picture: <paramref name="source"/> when the view has no effect. An effect whose
    /// shader is not built is left out.
    /// </summary>
    private Result<GpuTexture> RecordPixelEffects(
        RenderGraph graph,
        in RenderFrame frame,
        CameraView camera,
        GpuTexture source,
        Size sourceSize
    )
    {
        _pixelEffectRows.Clear();
        _pixelEffectPasses.Clear();
        foreach (CameraEffect effect in camera.CameraEffects.Effects)
        {
            if (effect.Kind != EffectKind.Pixel)
                continue;

            if (!_pixelEffectEntries.TryGetValue(effect.Shader, out ShaderEntry entry))
            {
                entry = new ShaderEntry
                {
                    Module = _pixelEffect,
                    Name = "ApplyPixelEffect",
                    Stage = ShaderStage.Compute,
                    TypeArguments = [effect.Shader],
                };
                _pixelEffectEntries[effect.Shader] = entry;
            }

            GpuState state = _gpu.GetState(entry);
            if (state == GpuState.Failed)
                frame.Fail(
                    RenderFailure.PostEffect,
                    $"The pixel effect {effect.Shader.Type} is not applied",
                    "its shader did not build."
                );

            if (state != GpuState.Ready)
                continue;

            _pixelEffectPasses.Add(entry);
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
            return Result.Success(source);

        // Two pictures in turn: each pass reads the one that the pass before wrote.
        Span<Result<GpuTexture>> pictures =
        [
            GetPixelEffectPicture("Pixel effects A", sourceSize, camera.View.Index),
            GetPixelEffectPicture("Pixel effects B", sourceSize, camera.View.Index),
        ];
        Result<GpuSampler> sampler = _gpu.GetSampler(Samplers.TrilinearClamp);
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription(
                "Pixel effect constants",
                (long)
                    BitOperations.RoundUpToPowerOf2(
                        (ulong)Math.Max(_pixelEffectRows.Count * Marshal.SizeOf<PixelEffectConstants>(), 256)
                    )
            ),
            camera.View.Index
        );
        Result found = Result.FindFailure(pictures[0], pictures[1], sampler, constants);
        if (!found.Ok)
            return Result.Failure(found.Error);

        Span<PixelEffectConstants> rows = CollectionsMarshal.AsSpan(_pixelEffectRows);
        GpuTexture read = source;
        for (int i = 0; i < rows.Length; i++)
        {
            GpuTexture written = pictures[i % 2].Value;
            rows[i] = rows[i] with { Source = read.Id, Sampler = sampler.Value.Id, Destination = written.Id };
            read = written;
        }

        if (!graph.Upload(constants.Value, rows))
            return Result.Failure("the upload ring has no room for the pixel effects' constants.");

        read = source;
        for (int i = 0; i < rows.Length; i++)
        {
            GpuTexture written = pictures[i % 2].Value;
            graph
                .Compute(
                    "Pixel effect",
                    _pixelEffectPasses[i],
                    new GpuConstants(constants.Value.Id, (uint)i),
                    RenderStage.PostEffects
                )
                .Reads(read)
                .Reads(camera.CameraEffects.Params)
                .Writes(written)
                .DispatchOver(sourceSize.Width, sourceSize.Height);
            read = written;
        }

        return Result.Success(read);
    }

    private Result<GpuTexture> GetPixelEffectPicture(string name, Size size, int view) =>
        _gpu.GetTransientTexture(
            new TextureDescription(name, size.Width, size.Height, GpuFormat.R16G16B16A16Sfloat),
            view
        );

    /// <summary>
    /// Records the auto exposure: the histogram of the source, then its average into the exposure.
    /// </summary>
    private void RecordExposure(
        RenderGraph graph,
        RenderStage stage,
        GpuTexture source,
        Size sourceSize,
        GpuBuffer exposureConstants,
        GpuTexture compensation,
        GpuBuffer histogram,
        GpuBuffer exposure
    )
    {
        graph
            .Compute("Auto exposure histogram", _histogram, new GpuConstants(exposureConstants.Id), stage)
            .Reads(source)
            .Writes(histogram)
            .DispatchOver(sourceSize.Width, sourceSize.Height);
        graph
            .Compute("Auto exposure average", _average, new GpuConstants(exposureConstants.Id), stage)
            .Reads(compensation)
            .Writes(histogram, exposure)
            .Dispatch(1);
    }

    /// <summary>
    /// Records the bloom: the source into level 0, each level into the next, then each level back into the one above.
    /// The tonemap does the last upsample.
    /// </summary>
    private void RecordBloom(
        RenderGraph graph,
        RenderStage stage,
        GpuTexture source,
        GpuBuffer exposure,
        GpuTexture bloom,
        Size bloomSize,
        int bloomLevels,
        GpuBuffer bloomConstants,
        in GpuBloomEffect bloomValues
    )
    {
        Size levelSize = bloomSize;
        graph
            .Compute("Bloom downsample first", _downsampleFirst, new GpuConstants(bloomConstants.Id), stage)
            .Reads(source, exposure)
            .Writes(bloom, 0)
            .DispatchOver(levelSize.Width, levelSize.Height);
        for (int level = 1; level < bloomLevels; level++)
        {
            levelSize = GetLevelSize(bloomSize, level);
            graph
                .Compute("Bloom downsample", _downsample, new GpuConstants(bloomConstants.Id, (uint)level), stage)
                .Reads(bloom, level - 1)
                .Writes(bloom, level)
                .DispatchOver(levelSize.Width, levelSize.Height);
        }

        for (int mip = bloomLevels - 1; mip >= 1; mip--)
        {
            float constant = Bloom.ComputeBlendFactor(bloomValues, mip, bloomLevels - 1);
            levelSize = GetLevelSize(bloomSize, mip - 1);
            GpuConstants header = new(bloomConstants.Id, (uint)(mip - 1), BitConverter.SingleToUInt32Bits(constant));
            graph
                .Compute("Bloom upsample", _upsample, header, stage)
                .Reads(bloom, mip)
                .Writes(bloom, mip - 1)
                .DispatchOver(levelSize.Width, levelSize.Height);
        }
    }

    /// <summary>
    /// Reads the exposure in stops back, and keeps the light that it shows as middle grey: 0.18 after the camera's
    /// exposure and those stops.
    /// </summary>
    private async Task ReadMiddleGreyAsync(GpuBuffer exposure, float cameraExposure)
    {
        try
        {
            Result<ReadOnlyMemory<byte>> read = await _gpu.ReadBackAsync(
                    exposure,
                    0,
                    sizeof(float),
                    CancellationToken.None
                )
                .ConfigureAwait(false);
            if (read.Ok)
            {
                float stops = MemoryMarshal.Read<float>(read.Value.Span);
                Volatile.Write(ref _middleGrey, 0.18 / Math.Max(cameraExposure * Math.Pow(2, stops), 1e-30));
            }
        }
        finally
        {
            Volatile.Write(ref _isReadingMiddleGrey, false);
        }
    }

    /// <summary>
    /// The view's exposure buffer: one float, its exposure in stops, which lasts across frames. The host reads it back
    /// for the middle grey stat.
    /// </summary>
    private Result<GpuBuffer> GetExposureBuffer(int index) =>
        _gpu.GetBuffer(
            new BufferDescription("Exposure", sizeof(float), BufferUsages.Storage | BufferUsages.Readback),
            index
        );

    /// <summary>
    /// Whether the view's exposure goes on from the frame before: the view did not reset and recorded its passes in the
    /// frame before.
    /// </summary>
    private bool HasHistory(in RenderView view) =>
        !view.IsReset && view.Index < _recordedFrames.Count && _recordedFrames[view.Index] + 1 == view.FrameCount;

    private async Task LoadLutAsync(Assets assets)
    {
        Result<TonemappingLut> loaded = await assets
            .LoadAsync(assets.Find<TonemappingLut>(LutPath), null, CancellationToken.None)
            .ConfigureAwait(false);
        _loadedLut.Enqueue(loaded);
    }
}
