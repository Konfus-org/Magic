// Ported from Bevy's crates/bevy_post_process/src/auto_exposure/ (settings.rs, buffers.rs, compensation_curve.rs),
// Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The values are those of AutoExposureEffect, Bevy's defaults where no volume sets them, read each frame, in place
//   of the AutoExposure component. Its range and filter are two numbers each.
// - The compensation curve is built from Magic's curve keys, straight lines between them, as Bevy's LinearSpline. A
//   straight segment gives the same entries for any count of samples, so each segment is sampled at its two ends in
//   place of SAMPLES_PER_SEGMENT points. The curve is not checked for order: entries that a segment out of order
//   would cover stay 0.
// - A curve with no range (Bevy's default, a flat line at 0) gets an inverse range of 0, in place of 1 / 0, so the
//   shader reads entry 0. Each entry is the same, so the result is the same.
using System.Runtime.InteropServices;
using Magic.Assets;

namespace Magic.PostEffects;

/// <summary>
/// The twin of <c>AutoExposureConstants</c> in <c>PostEffects/AutoExposure.slang</c>: Bevy's <c>AutoExposureUniform</c>
/// and <c>AutoExposureCompensationCurveUniform</c>, and the resources of the two passes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct AutoExposureConstants
{
    public uint Color;
    public uint Compensation;
    public uint Histogram;
    public uint Exposure;
    public float MinLogLum;
    public float InvLogLumRange;
    public float LogLumRange;
    public float LowPercent;
    public float HighPercent;
    public float SpeedUp;
    public float SpeedDown;
    public float ExponentialTransitionDistance;
    public float CurveMinLogLum;
    public float CurveInvLogLumRange;
    public float MinCompensation;
    public float CompensationRange;
    public float DeltaTime;
}

/// <summary>
/// Bevy's auto exposure on the CPU: the uniform from the eye's values, and the compensation curve's table.
/// </summary>
internal static class AutoExposure
{
    /// <summary>
    /// Entries in the compensation curve's table: Bevy's <c>LUT_SIZE</c>.
    /// </summary>
    public const int LutSize = 256;

    /// <summary>
    /// Bins of the histogram: Bevy's <c>HISTOGRAM_BIN_COUNT</c>.
    /// </summary>
    public const int HistogramBinCount = 64;

    /// <summary>
    /// The compensation curve: x is the average log luminance, y the compensation in stops. It adds -2.5 stops at each
    /// light: the mean light becomes 0.18, the middle grey that a camera's light meter is set to and that AgX keeps
    /// in the middle of the display.
    /// </summary>
    private static readonly CurveKey[] _compensation = [new(-8, -2.5f), new(8, -2.5f)];

    /// <summary>
    /// The exposure in stops that a view starts at, as Bevy's <c>prepare_buffers</c> sets it.
    /// </summary>
    public static float GetInitialState(in GpuAutoExposureEffect eye) => Math.Clamp(0f, eye.MinEv, eye.MaxEv);

    /// <summary>
    /// The constants of the two passes, as Bevy's <c>prepare_buffers</c> and <c>prepare_asset</c> make them, with the
    /// curve's table written into <paramref name="lut"/>.
    /// </summary>
    public static AutoExposureConstants CreateConstants(in GpuAutoExposureEffect eye, Span<byte> lut)
    {
        float minLogLum = eye.MinEv;
        float maxLogLum = eye.MaxEv;
        Curve curve = CreateCompensationCurve(_compensation, lut);
        float curveRange = curve.MaxLogLum - curve.MinLogLum;

        return new AutoExposureConstants
        {
            MinLogLum = minLogLum,
            InvLogLumRange = 1 / (maxLogLum - minLogLum),
            LogLumRange = maxLogLum - minLogLum,
            LowPercent = eye.FilterLow,
            HighPercent = eye.FilterHigh,
            SpeedUp = eye.SpeedBrighten,
            SpeedDown = eye.SpeedDarken,
            ExponentialTransitionDistance = eye.TransitionDistance,
            CurveMinLogLum = curve.MinLogLum,
            CurveInvLogLumRange = curveRange > 0 ? 1 / curveRange : 0,
            MinCompensation = curve.MinCompensation,
            CompensationRange = curve.MaxCompensation - curve.MinCompensation,
        };
    }

    /// <summary>
    /// Bevy's <c>AutoExposureCompensationCurve::from_curve</c> for a curve of straight lines between
    /// <paramref name="keys"/>: x is the average log luminance, y the compensation in stops. It writes the table
    /// into <paramref name="lut"/>, each entry 0 at the least compensation and 255 at the most.
    /// </summary>
    private static Curve CreateCompensationCurve(ReadOnlySpan<CurveKey> keys, Span<byte> lut)
    {
        lut.Clear();
        if (keys.IsEmpty)
            return default;

        float minLogLum = keys[0].At;
        float maxLogLum = keys[^1].At;
        float logLumRange = maxLogLum - minLogLum;
        Span<float> values = stackalloc float[LutSize];
        values.Clear();
        CurveKey previous = keys[0];
        float minCompensation = previous.Value;
        float maxCompensation = previous.Value;
        foreach (CurveKey current in keys[1..])
        {
            // Find the range of LUT entries that this line segment covers.
            float lutBegin = (previous.At - minLogLum) / logLumRange * (LutSize - 1);
            float lutEnd = (current.At - minLogLum) / logLumRange * (LutSize - 1);
            float lutInvRange = 1 / (lutEnd - lutBegin);

            // Iterate over all LUT entries whose pixel centers fall within the current segment.
            // A key out of order would reach past the table, so the entries stay inside it.
            int last = Math.Min((int)MathF.Floor(lutEnd), LutSize - 1);
            for (int i = Math.Max((int)MathF.Ceiling(lutBegin), 0); i <= last; i++)
            {
                float t = (i - lutBegin) * lutInvRange;
                values[i] = float.Lerp(previous.Value, current.Value, t);
                minCompensation = MathF.Min(minCompensation, values[i]);
                maxCompensation = MathF.Max(maxCompensation, values[i]);
            }

            previous = current;
        }

        float compensationRange = maxCompensation - minCompensation;
        if (compensationRange > 0)
        {
            float scale = 255 / compensationRange;
            for (int i = 0; i < LutSize; i++)
            {
                lut[i] = (byte)((values[i] - minCompensation) * scale);
            }
        }

        return new Curve(minLogLum, maxLogLum, minCompensation, maxCompensation);
    }

    /// <summary>
    /// The extents of a compensation curve: its least and most log luminance, and its least and most compensation.
    /// </summary>
    private readonly record struct Curve(
        float MinLogLum,
        float MaxLogLum,
        float MinCompensation,
        float MaxCompensation
    );
}
