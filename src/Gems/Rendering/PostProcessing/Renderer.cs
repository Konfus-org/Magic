using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.PostProcessing;

/// <summary>
/// The post effects of each view, from its HDR picture to its picture for the display.
/// </summary>
/// <remarks>
/// <para>
/// The chain is that of Bevy v0.20.1 (https://github.com/bevyengine/bevy): the eye's adaptation, the bloom and the AgX
/// tonemap. The auto exposure meters the picture into a histogram and moves the view's exposure towards its target. The
/// bloom downsamples the picture into a chain of levels and upsamples them back. The tonemap blends the bloom into
/// the picture, applies the exposure and the AgX LUT, and writes the display picture.
/// </para>
/// <para>
/// The exposure of each view lasts across frames, and starts again when the view resets. Render thread.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    private const string LutPath = "PostProcessing/Luts/AgX-default_contrast.ktx2";

    // The stage of the gem's passes: after the renderer's resolve, and before Core's output.
    private static readonly RenderStage _stage = new(170);

    // The modules of the camera effects that set the bloom and the eye's adaptation.
    private readonly AssetHandle<Shader> _bloomEffect;

    private readonly AssetHandle<Shader> _autoExposureEffect;

    private readonly GpuMaterials _materials;

    private readonly ShaderEntry _histogram;

    private readonly ShaderEntry _average;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsample;

    private readonly ShaderEntry _upsample;

    private readonly ShaderEntry _tonemap;

    // The module of the pass that runs a pixel effect.
    private readonly AssetHandle<Shader> _pixelEffect;

    // The entry of the pixel effect pass for each effect's struct, and the line of the failure banner for an effect
    // whose shader did not build.
    private readonly Dictionary<ShaderTypeArgument, (ShaderEntry Entry, string Failure)> _pixelEffectEntries = [];

    // The pixel effects of the view in work whose shaders are built, each with the entry of its pass.
    private readonly List<(ShaderEntry Entry, CameraEffect Effect)> _pixelEffectPasses = [];

    // The 3D look-up table of the tonemap, as Bevy's TonemappingLuts hold it. The tonemap reads it at the
    // log-encoded color and gets the color for the display, linear.
    private readonly GpuLookupTable _lut;

    internal Renderer(Assets assets, GpuMaterials materials)
    {
        _materials = materials;
        _histogram = ShaderEntry.Create(assets, "PostProcessing/AutoExposure", "ComputeHistogram");
        _average = ShaderEntry.Create(assets, "PostProcessing/AutoExposure", "ComputeAverage");
        _downsampleFirst = ShaderEntry.Create(assets, "PostProcessing/Bloom", "DownsampleBloomFirst");
        _downsample = ShaderEntry.Create(assets, "PostProcessing/Bloom", "DownsampleBloom");
        _upsample = ShaderEntry.Create(assets, "PostProcessing/Bloom", "UpsampleBloom");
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
    }

    public Picture? RenderEffects(in RenderFrame frame, RenderGraph graph, in PostInputs input)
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
            frame.Fail(RenderFailureKind.Shader, "Auto exposure was not applied", "its shaders did not build.");

        if (bloomState == GpuState.Failed)
            frame.Fail(RenderFailureKind.Shader, "Bloom was not drawn", "its shaders did not build.");

        if (tonemapState == GpuState.Failed)
        {
            frame.Fail(RenderFailureKind.Shader, "The tonemap was not applied", "its shader did not build.");

            return null;
        }

        // The passes of the view: the auto exposure, the bloom and the tonemap. Without the auto exposure, the exposure
        // stays at its first value. Without the bloom, the tonemap adds none.
        // A display picture that another gem made stays: a debug view of data shows as it is, so the bloom and the
        // tonemap do not run. The eye still adapts, so the exposure is right when the debug view ends.
        bool isTonemapped = input.Picture.Display is null;
        bool hasExposure = exposureState.IsUsable;
        bool hasBloom = bloomState.IsUsable && isTonemapped;
        CameraView camera = input.View;
        RenderView view = camera.View;
        if (
            !TryGetDefaults(frame, _bloomEffect, out BloomEffect bloomDefaults)
            || !TryGetDefaults(frame, _autoExposureEffect, out AutoExposureEffect autoExposureDefaults)
        )
        {
            return null;
        }

        BloomEffect bloomValues = BlendEffect(camera, _bloomEffect, bloomDefaults);
        AutoExposureEffect autoExposure = BlendEffect(camera, _autoExposureEffect, autoExposureDefaults);

        Size sourceSize = input.Picture.Size;
        if (ApplyPixelEffects(frame, graph, camera, sourceSize, input.Picture.Hdr) is not { } source)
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
                    LevelCount: bloomLevels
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

        // The exposure of the view in stops: one float, which lasts across frames.
        Kept<GpuBuffer> keptExposure = graph.GetKept(
            frame,
            new BufferDescription(PostProcessingResources.Exposure, sizeof(float))
        );
        GpuBuffer exposure = keptExposure.Resource;

        // The constants and the data that each frame sends.
        AutoExposureConstants exposureRow = AutoExposure.CreateConstants(autoExposure) with
        {
            Source = source,
            Compensation = compensation,
            Histogram = histogram,
            Exposure = exposure,
            DeltaTimeSec = (float)frame.AppDeltaSec,
        };
        BloomConstants bloomRow = new()
        {
            Source = source,
            Bloom = bloom,
            Sampler = sampler,
            ThresholdPrecomputations = Bloom.GetThresholdPrecomputations(bloomValues),
            Exposure = exposure,
        };
        float bloomConstant = hasBloom ? Bloom.ComputeBlendFactor(bloomValues, 0, bloomLevels - 1) : 0;
        TonemapConstants tonemapRow = new()
        {
            Source = source,
            Sampler = sampler,
            Bloom = bloom,
            Exposure = exposure,
            Lut = lut,
            Display = display,
            BloomConstant = bloomConstant,
        };
        GpuBuffer exposureConstants = graph.GetConstants(
            frame,
            PostProcessingResources.AutoExposureConstants,
            exposureRow
        );
        GpuBuffer bloomConstants = graph.GetConstants(frame, PostProcessingResources.BloomConstants, bloomRow);
        GpuBuffer tonemapConstants = graph.GetConstants(frame, PostProcessingResources.TonemapConstants, tonemapRow);
        if (frame.LacksResource)
            return null;

        // The table never changes, so its texels go to the GPU only while the texture is stale.
        if (keptCompensation.IsStale && !graph.Upload(frame, compensation, AutoExposure.CompensationLut))
            return null;

        // The exposure goes on from the frames before while its buffer holds what the passes wrote. A view without
        // that, such as a new view or a view after a flush, takes the exposure of its own first frames, from Bevy's
        // initial state.
        if (keptExposure.IsStale || !hasExposure)
        {
            graph.Upload(frame, exposure, [AutoExposure.GetInitialState(autoExposure)]);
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
                .Compute("Compute exposure histogram", _histogram, exposureHeader, _stage)
                .Reads(exposureConstants, source)
                .Writes(histogram)
                .DispatchOver(sourceSize.Width, sourceSize.Height);
            graph
                .Compute("Compute exposure average", _average, exposureHeader, _stage)
                .Reads(exposureConstants, compensation)
                .Writes(histogram, exposure)
                .Dispatch(1);
        }

        // The bloom: the source into level 0, each level into the next, then each level back into the one above.
        if (hasBloom)
        {
            graph
                .Compute("Downsample bloom first", _downsampleFirst, new GpuConstants(bloomConstants.Id), _stage)
                .Reads(bloomConstants, source, exposure)
                .Writes(bloom, 0)
                .DispatchOver(bloomSize.Width, bloomSize.Height);
            for (int level = 1; level < bloomLevels; level++)
            {
                Size levelSize = GetLevelSize(bloomSize, level);
                GpuConstants header = new(bloomConstants.Id, (uint)level);
                graph
                    .Compute("Downsample bloom", _downsample, header, _stage)
                    .Reads(bloomConstants)
                    .Reads(bloom, level - 1)
                    .Writes(bloom, level)
                    .DispatchOver(levelSize.Width, levelSize.Height);
            }

            for (int level = bloomLevels - 1; level >= 1; level--)
            {
                float constant = Bloom.ComputeBlendFactor(bloomValues, level, bloomLevels - 1);
                Size levelSize = GetLevelSize(bloomSize, level - 1);
                GpuConstants header = new(
                    bloomConstants.Id,
                    (uint)(level - 1),
                    BitConverter.SingleToUInt32Bits(constant)
                );
                graph
                    .Compute("Upsample bloom", _upsample, header, _stage)
                    .Reads(bloomConstants)
                    .Reads(bloom, level)
                    .Writes(bloom, level - 1)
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

    // The values defaults, each moved towards the value of the camera effect
    // effect by its weight at the camera of camera. T
    // holds only floats.
    private static T BlendEffect<T>(CameraView camera, AssetHandle<Shader> effect, T defaults)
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

    // Gets the values of the camera effect effect where no volume sets them: the initializers of
    // its struct, as GpuMaterials.GetDefaultParams reads them. False while they load, or when the
    // shader failed.
    private bool TryGetDefaults<T>(in RenderFrame frame, AssetHandle<Shader> effect, out T defaults)
        where T : unmanaged
    {
        defaults = default;
        GpuState state = _materials.GetDefaultParams(effect, out ReadOnlySpan<byte> bytes);
        if (state == GpuState.Loading)
            return false;

        if (state.IsUsable && bytes.Length >= Unsafe.SizeOf<T>())
        {
            defaults = MemoryMarshal.Read<T>(bytes);

            return true;
        }

        frame.Fail(RenderFailureKind.Shader, "The post effects were not applied", "a camera effect did not build.");

        return false;
    }

    // Records a pass for each pixel effect of camera, each on the picture that the one before
    // wrote, the first one on picture. An effect whose shader is not built is left out.
    // Returns: The last picture, which is picture when the view has no effect. Null when the step stops, because an
    // ask of the step failed.
    private GpuTexture? ApplyPixelEffects(
        in RenderFrame frame,
        RenderGraph graph,
        CameraView camera,
        Size sourceSize,
        GpuTexture picture
    )
    {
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
                    $"The pixel effect {effect.Shader.Type} was not applied"
                );
                _pixelEffectEntries[effect.Shader] = pass;
            }

            GpuState state = graph.GetState(pass.Entry);
            if (state == GpuState.Failed)
                frame.Fail(RenderFailureKind.Shader, pass.Failure, "its shader did not build.");

            if (!state.IsUsable)
                continue;

            _pixelEffectPasses.Add((pass.Entry, effect));
        }

        if (_pixelEffectPasses.Count == 0)
            return picture;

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
            graph.GetTexture(frame, description with { Handle = PostProcessingResources.PixelEffectsB }),
        ];
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        GpuBuffer constants = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                PostProcessingResources.ApplyPixelEffectConstants,
                (long)_pixelEffectPasses.Count * Unsafe.SizeOf<ApplyPixelEffectConstants>()
            )
        );
        Span<ApplyPixelEffectConstants> rows = graph.Upload<ApplyPixelEffectConstants>(
            frame,
            constants,
            _pixelEffectPasses.Count
        );
        if (frame.LacksResource)
            return null;

        for (int i = 0; i < rows.Length; i++)
        {
            (ShaderEntry entry, CameraEffect effect) = _pixelEffectPasses[i];
            GpuTexture written = pictures[i % 2];
            rows[i] = new ApplyPixelEffectConstants
            {
                Source = picture,
                Sampler = sampler,
                Output = written,
                Params = camera.CameraEffects.Params,
                ParamsOffset = effect.ParamsOffset,
                Weight = effect.Weight,
            };
            graph
                .Compute("Apply pixel effect", entry, new GpuConstants(constants.Id, (uint)i), _stage)
                .Reads(constants, picture)
                .Reads(camera.CameraEffects.Params)
                .Writes(written)
                .DispatchOver(sourceSize.Width, sourceSize.Height);
            picture = written;
        }

        return picture;
    }
}

/// <summary>
/// What the post effects take for each view: the view and its picture.
/// </summary>
internal readonly record struct PostInputs(CameraView View, Picture Picture);
