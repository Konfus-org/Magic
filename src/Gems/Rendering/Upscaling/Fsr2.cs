using System.Drawing;
using System.Numerics;

namespace Magic.Upscaling;

/// <summary>
/// The CPU side of AMD's FSR 2.2 (<c>ffx_fsr2.cpp</c>, commit 1680d1ed, MIT): the quality modes, the jitter, and the
/// constants that <c>ffxFsr2ContextDispatch</c> fills for the passes.
/// </summary>
/// <remarks>
/// Changes from the source: the context is the view's <see cref="Fsr2Context"/>, and the flags are Magic's, fixed:
/// HDR colour, motion vectors at the render size without jitter, reversed depth with no far plane, and auto
/// exposure. So each function keeps only the branch of those flags.
/// </remarks>
internal static class Fsr2
{
    /// <summary>
    /// <c>ffx_fsr2_resources.h</c>'s <c>FFX_FSR2_SHADING_CHANGE_MIP_LEVEL</c>.
    /// </summary>
    public const int ShadingChangeMipLevel = 4;

    /// <summary>
    /// C's <c>FLT_EPSILON</c>.
    /// </summary>
    private const float FltEpsilon = 1.1920929e-7f;

    /// <summary>
    /// <c>ffxFsr2GetUpscaleRatioFromQualityMode</c>.
    /// </summary>
    public static float GetUpscaleRatioFromQualityMode(UpscalingQuality qualityMode) =>
        qualityMode switch
        {
            UpscalingQuality.Quality => 1.5f,
            UpscalingQuality.Balanced => 1.7f,
            UpscalingQuality.Performance => 2.0f,
            UpscalingQuality.UltraPerformance => 3.0f,
            _ => throw new ArgumentOutOfRangeException(nameof(qualityMode), qualityMode, "no FSR2 quality mode."),
        };

    /// <summary>
    /// <c>ffxFsr2GetJitterPhaseCount</c>, with the display width over the render width as one ratio.
    /// </summary>
    public static int GetJitterPhaseCount(float displayOverRender)
    {
        const float BasePhaseCount = 8.0f;

        return (int)(BasePhaseCount * MathF.Pow(displayOverRender, 2.0f));
    }

    /// <summary>
    /// <c>ffxFsr2GetJitterOffset</c>: the jitter of frame <paramref name="index"/> in pixels, from the Halton sequence
    /// (2, 3).
    /// </summary>
    public static Vector2 GetJitterOffset(uint index, int phaseCount)
    {
        int phase = (int)(index % (uint)phaseCount) + 1;

        return new Vector2(Halton(phase, 2) - 0.5f, Halton(phase, 3) - 0.5f);
    }

    /// <summary>
    /// <c>fsr2Dispatch</c>'s part that fills the constants of one frame, from <paramref name="previous"/>, the constants of the frame before
    /// from the frame before. <paramref name="jitter"/> is the frame's jitter in pixels, <paramref name="near"/> the
    /// metres to the near plane, and <paramref name="deltaTime"/> the seconds since the last frame.
    /// </summary>
    public static Fsr2Constants UpdateConstants(
        in Fsr2Constants previous,
        bool resetAccumulation,
        Size renderSize,
        Size displaySize,
        Vector2 jitter,
        float near,
        float cameraFovAngleVertical,
        float preExposure,
        double deltaTime
    )
    {
        Fsr2Constants constants = previous;
        constants.JitterOffset = jitter;
        constants.RenderSize = new Int2(renderSize.Width, renderSize.Height);
        constants.MaxRenderSize = constants.RenderSize;
        constants.DisplaySize = new Int2(displaySize.Width, displaySize.Height);
        constants.InputColorResourceDimensions = constants.RenderSize;

        // compute the horizontal FOV for the shader from the vertical one.
        float aspectRatio = renderSize.Width / (float)renderSize.Height;
        float cameraAngleHorizontal = MathF.Atan(MathF.Tan(cameraFovAngleVertical / 2) * aspectRatio) * 2;
        constants.TanHalfFov = MathF.Tan(cameraAngleHorizontal * 0.5f);
        constants.ViewSpaceToMetersFactor = 1.0f;

        // compute params to enable device depth to view space depth computation in shader
        constants.DeviceToViewDepth = GetDeviceToViewSpaceDepthParams(near, cameraFovAngleVertical, aspectRatio);

        // To be updated if resource is larger than the actual image size
        constants.DownscaleFactor = new Vector2(
            renderSize.Width / (float)displaySize.Width,
            renderSize.Height / (float)displaySize.Height
        );
        constants.PreviousFramePreExposure = constants.PreExposure;
        constants.PreExposure = preExposure != 0 ? preExposure : 1.0f;

        // motion vector data: Magic's motion is in UV units, from the last frame to this one, so the scale in pixels
        // is minus the render size, and FSR2 divides it by the render size.
        Vector2 motionVectorScale = new(-renderSize.Width, -renderSize.Height);
        constants.MotionVectorScale = motionVectorScale / new Vector2(renderSize.Width, renderSize.Height);

        // lock data, assuming jitter sequence length computation for now
        int jitterPhaseCount = GetJitterPhaseCount(displaySize.Width / (float)renderSize.Width);

        // init on first frame
        if (resetAccumulation || constants.JitterPhaseCount == 0)
        {
            constants.JitterPhaseCount = jitterPhaseCount;
        }
        else
        {
            int jitterPhaseCountDelta = (int)(jitterPhaseCount - constants.JitterPhaseCount);
            if (jitterPhaseCountDelta > 0)
                constants.JitterPhaseCount++;
            else if (jitterPhaseCountDelta < 0)
                constants.JitterPhaseCount--;
        }

        // convert delta time to seconds and clamp to [0, 1].
        constants.DeltaTime = (float)Math.Clamp(deltaTime, 0, 1);
        constants.FrameIndex = resetAccumulation ? 0 : constants.FrameIndex + 1;

        // shading change usage of the SPD mip levels.
        constants.LumaMipLevelToUse = ShadingChangeMipLevel;
        float mipDiv = 2 << constants.LumaMipLevelToUse;
        constants.LumaMipDimensions = new Int2(
            (int)(constants.MaxRenderSize.X / mipDiv),
            (int)(constants.MaxRenderSize.Y / mipDiv)
        );

        return constants;
    }

    /// <summary>
    /// <c>SpdSetup</c> of <c>ffx_spd.h</c> for the rectangle from (0, 0) of <paramref name="size"/>, with the mips
    /// from its size: the thread groups of the dispatch, and the constants.
    /// </summary>
    public static (UInt2 DispatchThreadGroupCountXY, Fsr2SpdConstants Constants) SpdSetup(Size size)
    {
        UInt2 workGroupOffset = new(0, 0);
        uint endIndexX = (uint)(size.Width - 1) / 64;
        uint endIndexY = (uint)(size.Height - 1) / 64;
        UInt2 dispatchThreadGroupCountXY = new(endIndexX + 1 - workGroupOffset.X, endIndexY + 1 - workGroupOffset.Y);

        // calculate based on rect width and height
        uint resolution = (uint)Math.Max(size.Width, size.Height);
        uint mips = (uint)MathF.Min(MathF.Floor(MathF.Log2(resolution)), 12);

        return (
            dispatchThreadGroupCountXY,
            new Fsr2SpdConstants
            {
                Mips = mips,
                NumWorkGroups = dispatchThreadGroupCountXY.X * dispatchThreadGroupCountXY.Y,
                WorkGroupOffset = workGroupOffset,
                RenderSize = new UInt2((uint)size.Width, (uint)size.Height),
            }
        );
    }

    /// <summary>
    /// <c>fsr2Dispatch</c>'s RCAS constants: <c>FsrRcasCon</c> of <c>ffx_fsr1.h</c> for FSR2's
    /// <paramref name="sharpness"/>, 0 to 1.
    /// </summary>
    public static Fsr2RcasConstants GetRcasConstants(float sharpness)
    {
        float sharpenessRemapped = (-2.0f * sharpness) + 2.0f;

        // Transform from stops to linear value.
        float linear = MathF.Pow(2, -sharpenessRemapped);
        uint half = BitConverter.HalfToUInt16Bits((Half)linear);

        return new Fsr2RcasConstants
        {
            RcasConfig0 = BitConverter.SingleToUInt32Bits(linear),
            RcasConfig1 = half | (half << 16),
            RcasConfig2 = 0,
            RcasConfig3 = 0,
        };
    }

    /// <summary>
    /// <c>halton</c>: the Halton number for <paramref name="index"/> and <paramref name="numberBase"/>.
    /// </summary>
    private static float Halton(int index, int numberBase)
    {
        float f = 1.0f;
        float result = 0.0f;
        for (int currentIndex = index; currentIndex > 0; )
        {
            f /= numberBase;
            result += f * (currentIndex % numberBase);
            currentIndex = (int)MathF.Floor(currentIndex / (float)numberBase);
        }

        return result;
    }

    /// <summary>
    /// <c>setupDeviceDepthToViewSpaceDepthParams</c> for depth that is inverted and infinite: FSR2's
    /// <c>cameraNear</c> is <c>FLT_MAX</c> and its <c>cameraFar</c> the near plane at <paramref name="near"/> metres.
    /// </summary>
    private static Vector4 GetDeviceToViewSpaceDepthParams(float near, float cameraFovAngleVertical, float aspect)
    {
        // make sure it has no impact if near and far plane values are swapped in dispatch params
        // the flags "inverted" and "infinite" will decide what transform to use: inverted swaps fMin and fMax, so
        // fMax is the smaller of the two.
        float fMax = MathF.Min(float.MaxValue, near);

        // a 0 0 0   x
        // 0 b 0 0   y
        // 0 0 c d   z
        // 0 0 e 0   1
        const float D = -1.0f; // for clarity
        const float MatrixElemC = 0.0f + FltEpsilon; // reversed, infinite
        float matrixElemE = fMax; // reversed, infinite

        // revert x and y coords
        float cotHalfFovY = MathF.Cos(0.5f * cameraFovAngleVertical) / MathF.Sin(0.5f * cameraFovAngleVertical);
        float a = cotHalfFovY / aspect;
        float b = cotHalfFovY;

        return new Vector4(D * MatrixElemC, matrixElemE, 1.0f / a, 1.0f / b);
    }
}

/// <summary>
/// What FSR2's context keeps for a view from frame to frame: the constants of the last frame, and the counter that
/// picks which of each pair of textures is read and which is written.
/// </summary>
internal readonly record struct Fsr2Context(Fsr2Constants Constants, uint ResourceFrameIndex);
