using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.Upscaling;

/// <summary>
/// AMD's FSR 2.2: the jitter of each frame, and the upscale of each view's lit picture to its output size, with the
/// passes and the resources of <c>ffx_fsr2.cpp</c>.
/// </summary>
/// <remarks>
/// <para>
/// The jitter step runs once a frame, before the views. It gives FSR2's jitter for the quality mode, the part of the
/// output's size that the world draws at, and FSR2's mip bias.
/// </para>
/// <para>
/// The upscale step runs for each view, in <see cref="ForwardStages.Resolve"/>, and dispatches FSR2's passes in the
/// order of <c>fsr2Dispatch</c>: the luminance pyramid, the reconstruction of the previous depth, the depth clip, the
/// locks, the accumulation and the RCAS sharpening. Each view keeps its own resources and its own
/// <see cref="Fsr2Context"/>. Render thread.
/// </para>
/// </remarks>
public sealed class Renderer : IRenderInto<TemporalJitter>, IRender<UpscaleInputs, ResolvedPicture>
{
    /// <summary>
    /// <c>FSR2_MAX_QUEUED_FRAMES</c>: the counter of each view's frames counts to it, then starts again.
    /// </summary>
    private const uint MaxQueuedFrames = 16;

    /// <summary>
    /// The side of the square of pixels that one thread group of the passes at the render size covers.
    /// </summary>
    private const int ThreadGroupWorkRegionDim = 8;

    /// <summary>
    /// The side of the square of pixels that one thread group of the RCAS pass covers.
    /// </summary>
    private const int ThreadGroupWorkRegionDimRcas = 16;

    private readonly UpscalingSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _computeLuminancePyramid;

    private readonly ShaderEntry _reconstructPreviousDepth;

    private readonly ShaderEntry _depthClip;

    private readonly ShaderEntry _lock;

    private readonly ShaderEntry _accumulate;

    private readonly ShaderEntry _rcas;

    private readonly ShaderEntry _clear;

    /// <summary>
    /// What FSR2 keeps for each view, by its index.
    /// </summary>
    private readonly List<Fsr2Context> _contexts = [];

    internal Renderer(UpscalingSettings settings, IGraphicsApi gpu, AssetManager assets)
    {
        _settings = settings;
        _gpu = gpu;
        _computeLuminancePyramid = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "ComputeLuminancePyramidPass");
        _reconstructPreviousDepth = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "ReconstructPreviousDepthPass");
        _depthClip = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "DepthClipPass");
        _lock = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "LockPass");
        _accumulate = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "AccumulatePass");
        _rcas = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "RcasPass");
        _clear = PassShaders.GetEntry(assets, "Upscaling/Fsr2", "ClearFsr2Texture");
    }

    /// <summary>
    /// The jitter step: <c>ffxFsr2GetJitterOffset</c> for this frame, with the phase count of the quality mode, and
    /// the render size and the mip bias that FSR2 asks for.
    /// </summary>
    /// <remarks>
    /// The step runs before the views, so the phase count comes from the quality mode's ratio, not from the sizes:
    /// the same count for each size that the ratio gives. FSR2 moves the picture right and down for a positive
    /// offset, as Magic's views apply it. The mip bias is FSR2's log2(render / display) - 1.
    /// </remarks>
    public TemporalJitter? Render(in RenderFrame frame, RenderGraph graph)
    {
        float ratio = Fsr2.GetUpscaleRatioFromQualityMode(_settings.Quality);
        int phaseCount = Fsr2.GetJitterPhaseCount(ratio);

        return new TemporalJitter(Fsr2.GetJitterOffset(frame.Index, phaseCount), 1 / ratio, MathF.Log2(1 / ratio) - 1);
    }

    /// <summary>
    /// The upscale step: <c>fsr2Dispatch</c> for one view.
    /// </summary>
    public ResolvedPicture? Render(in RenderFrame frame, RenderGraph graph, in UpscaleInputs input)
    {
        ForwardView view = input.View;
        int index = view.Index;
        while (_contexts.Count <= index)
        {
            _contexts.Add(default);
        }

        Size render = view.Size;
        Size display = view.OutputSize;

        // The resources of fsr2Create, each view's own: at the render size, at the display size, and the luminance
        // at half the render size with all its levels.
        string? error = null;
        GpuTexture preparedInputColor = GetTransientTexture(
            "FSR2 prepared input color",
            render,
            GpuFormat.R16G16B16A16Sfloat,
            index,
            ref error
        );
        GpuTexture dilatedVelocity1 = GetTexture(
            "FSR2 dilated velocity 1",
            render,
            GpuFormat.R16G16Sfloat,
            index,
            ref error
        );
        GpuTexture dilatedVelocity2 = GetTexture(
            "FSR2 dilated velocity 2",
            render,
            GpuFormat.R16G16Sfloat,
            index,
            ref error
        );
        GpuTexture dilatedDepth = GetTransientTexture(
            "FSR2 dilated depth",
            render,
            GpuFormat.R32Sfloat,
            index,
            ref error
        );
        GpuTexture lockStatus1 = GetTexture("FSR2 lock status 1", display, GpuFormat.R16G16Sfloat, index, ref error);
        GpuTexture lockStatus2 = GetTexture("FSR2 lock status 2", display, GpuFormat.R16G16Sfloat, index, ref error);
        GpuTexture lockInputLuma = GetTransientTexture(
            "FSR2 lock input luma",
            render,
            GpuFormat.R32Sfloat,
            index,
            ref error
        );
        GpuTexture newLocks = GetTexture("FSR2 new locks", display, GpuFormat.R8Unorm, index, ref error);
        GpuTexture internalUpscaled1 = GetTexture(
            "FSR2 internal upscaled 1",
            display,
            GpuFormat.R16G16B16A16Sfloat,
            index,
            ref error
        );
        GpuTexture internalUpscaled2 = GetTexture(
            "FSR2 internal upscaled 2",
            display,
            GpuFormat.R16G16B16A16Sfloat,
            index,
            ref error
        );
        Size luminanceSize = new(Math.Max(render.Width / 2, 1), Math.Max(render.Height / 2, 1));
        GpuTexture sceneLuminance = GetTexture(
            "FSR2 exposure mips",
            luminanceSize,
            GpuFormat.R32Sfloat,
            index,
            ref error,
            TextureDescription.GetFullLevels(luminanceSize.Width, luminanceSize.Height)
        );
        GpuTexture lumaHistory1 = GetTexture("FSR2 luma history 1", display, GpuFormat.R8G8B8A8Unorm, index, ref error);
        GpuTexture lumaHistory2 = GetTexture("FSR2 luma history 2", display, GpuFormat.R8G8B8A8Unorm, index, ref error);
        GpuTexture dilatedReactiveMasks = GetTransientTexture(
            "FSR2 dilated reactive masks",
            render,
            GpuFormat.R16G16Unorm,
            index,
            ref error
        );
        // The output's picture is also read back, as the HDR screenshot of the view.
        GpuTexture upscaledOutput = GetTransientTexture(
            "FSR2 upscaled output",
            display,
            GpuFormat.R16G16B16A16Sfloat,
            index,
            ref error,
            usage: TextureUsages.Storage | TextureUsages.Sampled | TextureUsages.CopySource
        );
        GpuBuffer reconstructedPreviousNearestDepth = GetBuffer(
            "FSR2 reconstructed previous nearest depth",
            (long)render.Width * render.Height * sizeof(uint),
            index,
            ref error
        );
        GpuBuffer spdGlobalAtomic = GetBuffer("FSR2 SPD atomic counter", sizeof(uint), index, ref error);
        GpuBuffer autoExposure = GetBuffer("FSR2 auto exposure", 2 * sizeof(float), index, ref error);
        GpuBuffer buffer = GetBuffer("FSR2 constants", Marshal.SizeOf<UpscaleConstants>(), index, ref error);
        Result<GpuSampler> linearClamp = _gpu.GetSampler(new SamplerDescription { Wrap = TextureWrap.Clamp });
        if (!linearClamp.Ok)
            error ??= linearClamp.Error;

        if (error is not null)
        {
            frame.Fail(RenderFailure.Resource, "Upscaling has no resources", error);

            return null;
        }

        // Prepare per frame descriptor tables
        Fsr2Context context = _contexts[index];
        bool isOddFrame = (context.ResourceFrameIndex & 1) != 0;
        GpuTexture lockStatusSrv = isOddFrame ? lockStatus2 : lockStatus1;
        GpuTexture lockStatusUav = isOddFrame ? lockStatus1 : lockStatus2;
        GpuTexture upscaledColorSrv = isOddFrame ? internalUpscaled2 : internalUpscaled1;
        GpuTexture upscaledColorUav = isOddFrame ? internalUpscaled1 : internalUpscaled2;
        GpuTexture dilatedMotionVectors = isOddFrame ? dilatedVelocity2 : dilatedVelocity1;
        GpuTexture previousDilatedMotionVectors = isOddFrame ? dilatedVelocity1 : dilatedVelocity2;
        GpuTexture lumaHistorySrv = isOddFrame ? lumaHistory2 : lumaHistory1;
        GpuTexture lumaHistoryUav = isOddFrame ? lumaHistory1 : lumaHistory2;
        bool resetAccumulation = view.IsReset;

        Fsr2Constants fsr2 = Fsr2.UpdateConstants(
            context.Constants,
            resetAccumulation,
            render,
            display,
            view.Matrices.Jitter,
            view.Matrices.Near,
            view.Matrices.VerticalFieldOfView,
            view.Exposure,
            frame.AppDeltaSec
        );
        (UInt2 luminanceGroups, Fsr2SpdConstants spd) = Fsr2.SpdSetup(render);
        UpscaleConstants constants = new()
        {
            Fsr2 = fsr2,
            Spd = spd,
            Rcas = Fsr2.GetRcasConstants(_settings.Sharpness),
            InputColor = input.Lit.Color,
            InputMotionVectors = view.Motion,
            InputDepth = view.Depth,
            AutoExposure = autoExposure,
            ReconstructedPreviousNearestDepth = reconstructedPreviousNearestDepth,
            DilatedMotionVectors = dilatedMotionVectors,
            PreviousDilatedMotionVectors = previousDilatedMotionVectors,
            DilatedDepth = dilatedDepth,
            InternalUpscaledColor = upscaledColorSrv,
            InternalUpscaledColorWrite = upscaledColorUav,
            LockStatus = lockStatusSrv,
            LockStatusWrite = lockStatusUav,
            LockInputLuma = lockInputLuma,
            NewLocks = newLocks,
            PreparedInputColor = preparedInputColor,
            LumaHistory = lumaHistorySrv,
            LumaHistoryWrite = lumaHistoryUav,
            UpscaledOutput = upscaledOutput,
            SceneLuminance = sceneLuminance,
            DilatedReactiveMasks = dilatedReactiveMasks,
            SpdGlobalAtomic = spdGlobalAtomic,
            LinearClamp = linearClamp.Value,
        };
        if (!graph.Upload(buffer, [constants]))
        {
            frame.Fail(RenderFailure.Resource, "Upscaling has no constants", "no room to upload.");

            return null;
        }

        // Clear on a reset what fsr2Dispatch clears, and what the backend makes with initial data of 0. The
        // luminance's levels are not cleared: the luminance pyramid writes the two that the passes read before they
        // read them.
        if (resetAccumulation)
        {
            graph.Clear(reconstructedPreviousNearestDepth);
            graph.Clear(spdGlobalAtomic);
            if (!graph.Upload(autoExposure, [new Vector2(-1.0f, 1e8f)]))
            {
                frame.Fail(RenderFailure.Resource, "Upscaling has no constants", "no room to upload.");

                return null;
            }

            Clear(graph, lockStatusSrv, display);
            Clear(graph, upscaledColorSrv, display);
        }

        _contexts[index] = new Fsr2Context(fsr2, (context.ResourceFrameIndex + 1) % MaxQueuedFrames);

        // The dispatches of fsr2Dispatch, in its order.
        GpuConstants header = new(buffer.Id);
        int dispatchSrcX = (render.Width + (ThreadGroupWorkRegionDim - 1)) / ThreadGroupWorkRegionDim;
        int dispatchSrcY = (render.Height + (ThreadGroupWorkRegionDim - 1)) / ThreadGroupWorkRegionDim;
        int dispatchDstX = (display.Width + (ThreadGroupWorkRegionDim - 1)) / ThreadGroupWorkRegionDim;
        int dispatchDstY = (display.Height + (ThreadGroupWorkRegionDim - 1)) / ThreadGroupWorkRegionDim;
        graph
            .Compute("FSR2 compute luminance pyramid", _computeLuminancePyramid, header, ForwardStages.Resolve)
            .Reads(buffer, input.Lit.Color)
            .Writes(sceneLuminance, autoExposure, spdGlobalAtomic)
            .Dispatch(luminanceGroups.X, luminanceGroups.Y);
        graph
            .Compute("FSR2 reconstruct previous depth", _reconstructPreviousDepth, header, ForwardStages.Resolve)
            .Reads(buffer, view.Motion, view.Depth, input.Lit.Color, autoExposure)
            .Writes(reconstructedPreviousNearestDepth, dilatedMotionVectors, dilatedDepth, lockInputLuma)
            .Dispatch((uint)dispatchSrcX, (uint)dispatchSrcY);
        graph
            .Compute("FSR2 depth clip", _depthClip, header, ForwardStages.Resolve)
            .Reads(
                buffer,
                reconstructedPreviousNearestDepth,
                dilatedMotionVectors,
                dilatedDepth,
                previousDilatedMotionVectors,
                view.Motion,
                input.Lit.Color,
                view.Depth,
                autoExposure
            )
            .Writes(dilatedReactiveMasks, preparedInputColor)
            .Dispatch((uint)dispatchSrcX, (uint)dispatchSrcY);
        graph
            .Compute("FSR2 lock", _lock, header, ForwardStages.Resolve)
            .Reads(buffer, lockInputLuma)
            .Writes(newLocks, reconstructedPreviousNearestDepth)
            .Dispatch((uint)dispatchSrcX, (uint)dispatchSrcY);
        graph
            .Compute("FSR2 accumulate", _accumulate, header, ForwardStages.Resolve)
            .Reads(
                buffer,
                autoExposure,
                dilatedReactiveMasks,
                dilatedMotionVectors,
                upscaledColorSrv,
                lockStatusSrv,
                preparedInputColor,
                sceneLuminance,
                lumaHistorySrv
            )
            .Writes(upscaledColorUav, lockStatusUav, newLocks, lumaHistoryUav)
            .Dispatch((uint)dispatchDstX, (uint)dispatchDstY);

        // dispatch RCAS
        int dispatchX = (display.Width + (ThreadGroupWorkRegionDimRcas - 1)) / ThreadGroupWorkRegionDimRcas;
        int dispatchY = (display.Height + (ThreadGroupWorkRegionDimRcas - 1)) / ThreadGroupWorkRegionDimRcas;
        graph
            .Compute("FSR2 RCAS", _rcas, header, ForwardStages.Resolve)
            .Reads(buffer, autoExposure, upscaledColorUav)
            .Writes(upscaledOutput)
            .Dispatch((uint)dispatchX, (uint)dispatchY);

        return new ResolvedPicture(upscaledOutput);
    }

    /// <summary>
    /// The backend's clear job: sets <paramref name="texture"/>, of <paramref name="size"/>, to 0.
    /// </summary>
    private void Clear(RenderGraph graph, GpuTexture texture, Size size) =>
        graph
            .Compute("FSR2 clear", _clear, new GpuConstants(texture.Id), ForwardStages.Resolve)
            .Writes(texture)
            .DispatchOver(size.Width, size.Height);

    /// <summary>
    /// Gets the view's texture of <paramref name="name"/>, or keeps in <paramref name="error"/> why not, when it has
    /// no error yet.
    /// </summary>
    private GpuTexture GetTexture(
        string name,
        Size size,
        GpuFormat format,
        int view,
        ref string? error,
        int levels = 1,
        TextureUsages usage = TextureUsages.Storage | TextureUsages.Sampled
    )
    {
        Result<GpuTexture> made = _gpu.GetTexture(
            new TextureDescription(name, size.Width, size.Height, format, usage, levels),
            view
        );
        if (!made.Ok)
            error ??= made.Error;

        return made.Value;
    }

    /// <summary>
    /// Gets the view's transient texture of <paramref name="name"/>, which the frame writes in full before it reads it,
    /// or keeps in <paramref name="error"/> why not, when it has no error yet.
    /// </summary>
    private GpuTexture GetTransientTexture(
        string name,
        Size size,
        GpuFormat format,
        int view,
        ref string? error,
        TextureUsages usage = TextureUsages.Storage | TextureUsages.Sampled
    )
    {
        Result<GpuTexture> made = _gpu.GetTransientTexture(
            new TextureDescription(name, size.Width, size.Height, format, usage),
            view
        );
        if (!made.Ok)
            error ??= made.Error;

        return made.Value;
    }

    /// <summary>
    /// Gets the view's buffer of <paramref name="name"/>, or keeps in <paramref name="error"/> why not, when it has no
    /// error yet.
    /// </summary>
    private GpuBuffer GetBuffer(string name, long bytes, int view, ref string? error)
    {
        Result<GpuBuffer> made = _gpu.GetBuffer(new BufferDescription(name, bytes), view);
        if (!made.Ok)
            error ??= made.Error;

        return made.Value;
    }
}

/// <summary>
/// What the upscale step takes: the view, and its lit picture.
/// </summary>
public readonly record struct UpscaleInputs(ForwardView View, LitPicture Lit);
