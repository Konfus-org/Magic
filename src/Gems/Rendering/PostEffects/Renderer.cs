using System.Collections.Concurrent;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.PostEffects;

/// <summary>
/// What the post effects take for each view: the view, its lit picture, and the picture of a temporal gem when one made
/// it.
/// </summary>
public readonly record struct PostInputs(ForwardView View, LitPicture Lit, ResolvedPicture? Resolved);

/// <summary>
/// What the adaptation step takes for each view: the view.
/// </summary>
public readonly record struct AdaptationInputs(ForwardView View);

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

    private readonly PostEffectsSettings _settings;

    /// <summary>
    /// The settings of the view in work: <see cref="_settings"/>, with the values of the bloom and of the eye's
    /// adaptation moved towards those of the volumes at the view's camera.
    /// </summary>
    private readonly PostEffectsSettings _viewSettings = new();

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
    /// The compensation curve's table, written each frame from the settings.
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

    internal Renderer(PostEffectsSettings settings, IGraphicsApi gpu, AssetManager assets)
    {
        _settings = settings;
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
        ForwardView view = input.View;
        Result<GpuBuffer> exposure = GetExposureBuffer(view.Index);
        if (!exposure.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The eye's adaptation is not read", exposure.Error);

            return null;
        }

        if (!HasHistory(view) && !graph.Upload(exposure.Value, [AutoExposure.GetInitialState(GetViewSettings(view))]))
        {
            frame.Fail(RenderFailure.Resource, "The eye's adaptation is not read", "the upload ring has no room.");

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

        // Until the LUT and the shaders are ready, the forward renderer shows the lit picture.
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
        RenderStage stage = ForwardStages.PostEffects;
        ForwardView view = input.View;
        int index = view.Index;
        PostEffectsSettings settings = GetViewSettings(view);

        // The source: the temporal gem's picture at the output size, else the lit picture at the view's size.
        GpuTexture source = input.Resolved?.Color ?? input.Lit.Color;
        Size sourceSize = input.Resolved is null ? view.Size : view.OutputSize;
        Result<GpuTexture> afterEffects = RecordPixelEffects(graph, frame, view, source, sourceSize);
        if (!afterEffects.Ok)
            return afterEffects;

        source = afterEffects.Value;
        (Size bloomSize, int bloomLevels) = Bloom.GetTextureSize(settings, sourceSize);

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
        Result<GpuSampler> sampler = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Linear,
                Wrap = TextureWrap.Clamp,
                MipFilter = TextureFilter.Linear,
            }
        );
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
        AutoExposureConstants exposureRow = AutoExposure.CreateConstants(settings, _compensation) with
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
            ThresholdPrecomputations = Bloom.GetThresholdPrecomputations(settings),
            Exposure = exposure.Value.Id,
        };
        (float bloomConstant, float bloomDestination) = hasBloom
            ? Bloom.GetBlend(settings, 0, bloomLevels - 1)
            : (0, 1);
        TonemappingConstants tonemapRow = new()
        {
            Source = source.Id,
            Sampler = sampler.Value.Id,
            Bloom = bloom.Value.Id,
            Exposure = exposure.Value.Id,
            Lut = lut.Value.Id,
            Display = display.Value.Id,
            BloomConstant = bloomConstant,
            BloomDestinationFactor = bloomDestination,
            Black = _settings.HasBlackLevel ? _eigengrau : Vector3.Zero,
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
            if (!graph.Upload(exposure.Value, [AutoExposure.GetInitialState(settings)]))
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
                settings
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
    /// Gets the settings for <paramref name="view"/>: the gem's, with each value that a camera effect sets moved
    /// towards the effect's by its weight at the view's camera. They hold until the next call.
    /// </summary>
    private PostEffectsSettings GetViewSettings(ForwardView view)
    {
        PostEffectsSettings from = _settings;
        PostEffectsSettings to = _viewSettings;
        to.AutoExposureMinEv = from.AutoExposureMinEv;
        to.AutoExposureMaxEv = from.AutoExposureMaxEv;
        to.AutoExposureFilterLow = from.AutoExposureFilterLow;
        to.AutoExposureFilterHigh = from.AutoExposureFilterHigh;
        to.AutoExposureSpeedBrighten = from.AutoExposureSpeedBrighten;
        to.AutoExposureSpeedDarken = from.AutoExposureSpeedDarken;
        to.AutoExposureTransitionDistance = from.AutoExposureTransitionDistance;
        to.AutoExposureCompensation = from.AutoExposureCompensation;
        to.BloomIntensity = from.BloomIntensity;
        to.BloomLowFrequencyBoost = from.BloomLowFrequencyBoost;
        to.BloomLowFrequencyBoostCurvature = from.BloomLowFrequencyBoostCurvature;
        to.BloomHighPassFrequency = from.BloomHighPassFrequency;
        to.BloomThreshold = from.BloomThreshold;
        to.BloomThresholdSoftness = from.BloomThresholdSoftness;
        to.BloomCompositeMode = from.BloomCompositeMode;
        to.BloomMaxMipDimension = from.BloomMaxMipDimension;
        if (view.CameraEffects.TryGet(_bloomEffect, out GpuBloomEffect bloom, out float weight))
        {
            to.BloomIntensity = float.Lerp(to.BloomIntensity, bloom.Intensity, weight);
            to.BloomLowFrequencyBoost = float.Lerp(to.BloomLowFrequencyBoost, bloom.LowFrequencyBoost, weight);
            to.BloomLowFrequencyBoostCurvature = float.Lerp(
                to.BloomLowFrequencyBoostCurvature,
                bloom.LowFrequencyBoostCurvature,
                weight
            );
            to.BloomHighPassFrequency = float.Lerp(to.BloomHighPassFrequency, bloom.HighPassFrequency, weight);
            to.BloomThreshold = float.Lerp(to.BloomThreshold, bloom.Threshold, weight);
            to.BloomThresholdSoftness = float.Lerp(to.BloomThresholdSoftness, bloom.ThresholdSoftness, weight);
        }

        if (view.CameraEffects.TryGet(_autoExposureEffect, out GpuAutoExposureEffect eye, out weight))
        {
            to.AutoExposureMinEv = float.Lerp(to.AutoExposureMinEv, eye.MinEv, weight);
            to.AutoExposureMaxEv = float.Lerp(to.AutoExposureMaxEv, eye.MaxEv, weight);
            to.AutoExposureFilterLow = float.Lerp(to.AutoExposureFilterLow, eye.FilterLow, weight);
            to.AutoExposureFilterHigh = float.Lerp(to.AutoExposureFilterHigh, eye.FilterHigh, weight);
            to.AutoExposureSpeedBrighten = float.Lerp(to.AutoExposureSpeedBrighten, eye.SpeedBrighten, weight);
            to.AutoExposureSpeedDarken = float.Lerp(to.AutoExposureSpeedDarken, eye.SpeedDarken, weight);
            to.AutoExposureTransitionDistance = float.Lerp(
                to.AutoExposureTransitionDistance,
                eye.TransitionDistance,
                weight
            );
        }

        return to;
    }

    /// <summary>
    /// Records a pass for each pixel effect of <paramref name="view"/>, each on the picture that the one before
    /// wrote, and returns the last picture: <paramref name="source"/> when the view has no effect. An effect whose
    /// shader is not built is left out.
    /// </summary>
    private Result<GpuTexture> RecordPixelEffects(
        RenderGraph graph,
        in RenderFrame frame,
        ForwardView view,
        GpuTexture source,
        Size sourceSize
    )
    {
        _pixelEffectRows.Clear();
        _pixelEffectPasses.Clear();
        foreach (CameraEffect effect in view.CameraEffects.Effects)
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
                    Params = view.CameraEffects.Params.Id,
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
            GetPixelEffectPicture("Pixel effects A", sourceSize, view.Index),
            GetPixelEffectPicture("Pixel effects B", sourceSize, view.Index),
        ];
        Result<GpuSampler> sampler = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Linear,
                Wrap = TextureWrap.Clamp,
                MipFilter = TextureFilter.Linear,
            }
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription(
                "Pixel effect constants",
                (long)
                    System.Numerics.BitOperations.RoundUpToPowerOf2(
                        (ulong)Math.Max(_pixelEffectRows.Count * Marshal.SizeOf<PixelEffectConstants>(), 256)
                    )
            ),
            view.Index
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
                    ForwardStages.PostEffects
                )
                .Reads(read)
                .Reads(view.CameraEffects.Params)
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
        PostEffectsSettings settings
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
            (float constant, float destination) = Bloom.GetBlend(settings, mip, bloomLevels - 1);
            levelSize = GetLevelSize(bloomSize, mip - 1);
            GpuConstants header = new(
                bloomConstants.Id,
                (uint)(mip - 1),
                BitConverter.SingleToUInt32Bits(constant),
                BitConverter.SingleToUInt32Bits(destination)
            );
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
    private bool HasHistory(in ForwardView view) =>
        !view.IsReset && view.Index < _recordedFrames.Count && _recordedFrames[view.Index] + 1 == view.FrameCount;

    private async Task LoadLutAsync(AssetManager assets)
    {
        Result<TonemappingLut> loaded = await assets
            .LoadAsync(assets.Find<TonemappingLut>(LutPath), null, CancellationToken.None)
            .ConfigureAwait(false);
        _loadedLut.Enqueue(loaded);
    }
}
