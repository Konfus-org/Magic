using System.Diagnostics.Metrics;
using System.Globalization;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// The meters of a run: Core's own, <c>Magic.Core</c>, with its instruments and the names of their tag keys, and those
/// that the gems make with <see cref="CreateMeter"/>.
/// </summary>
/// <remarks>
/// .NET gives each instrument of the process to each listener. Each meter thus carries its run as its scope, so that
/// what listens for a run hears that run alone (<see cref="Has"/>). Instruments are named <c>magic.core.*</c>, and
/// their time is in seconds.
/// </remarks>
public sealed class Metrics : Disposable
{
    public const string RenderFrameDuration = "magic.core.render.frame.duration";

    /// <summary>
    /// The gem a hook belongs to, named as the project lists it.
    /// </summary>
    public const string GemNameTag = "magic.core.gem.name";

    /// <summary>
    /// The hook a gem ran, such as <c>Update</c> or <c>Render</c>.
    /// </summary>
    public const string HookTag = "magic.core.gem.hook";

    /// <summary>
    /// The name of the step, such as <c>World</c>.
    /// </summary>
    public const string StepTag = "magic.core.step";

    /// <summary>
    /// The phase of a load that a duration measures.
    /// </summary>
    public const string PhaseTag = "magic.core.phase";

    /// <summary>
    /// The asset type that a load phase belongs to.
    /// </summary>
    public const string TypeTag = "magic.core.assets.type";

    /// <summary>
    /// The name of the GPU resource that a value is of, such as <c>Vertices</c>.
    /// </summary>
    public const string ResourceTag = "magic.core.gpu.resource";

    private static readonly string[] _hookNames = Enum.GetNames<Hook>();

    internal Metrics()
    {
        Meter meter = Track(CreateMeter("Magic.Core"));
        FrameDurations = meter.CreateHistogram<double>("magic.core.frame.duration", "s", "From one frame to the next.");
        FrameWorkDurations = meter.CreateHistogram<double>(
            "magic.core.frame.work.duration",
            "s",
            "The game thread's work on a frame."
        );
        RenderFrameDurations = meter.CreateHistogram<double>(
            RenderFrameDuration,
            "s",
            "From one frame the render thread draws to the next, the waits for the GPU and the display among it."
        );
        StepDurations = meter.CreateHistogram<double>(
            "magic.core.step.duration",
            "s",
            "One step of Core's own in the run's loop."
        );
        HookDurations = meter.CreateHistogram<double>("magic.core.gem.hook.duration", "s", "One gem's hook.");
        AssetLoadDurations = meter.CreateHistogram<double>(
            "magic.core.assets.load.duration",
            "s",
            "One phase of an asset's load."
        );
        AssetIndexDurations = meter.CreateHistogram<double>(
            "magic.core.assets.index.duration",
            "s",
            "One build of the asset index."
        );
        WorldLoadDurations = meter.CreateHistogram<double>(
            "magic.core.world.load.duration",
            "s",
            "One phase of a world's load, save or restore."
        );
        GpuUploadSizes = meter.CreateCounter<long>(
            "magic.core.gpu.upload.size",
            "By",
            "What Core uploads into a resource of the GPU."
        );
        GpuPoolUsages = meter.CreateGauge<long>(
            "magic.core.gpu.pool.usage",
            "By",
            "The part of a pool on the GPU that holds content."
        );
        GpuFlushes = meter.CreateCounter<int>(
            "magic.core.gpu.flushes",
            "{flush}",
            "The times that each step lost what the frames before drew."
        );
    }

    internal Histogram<double> FrameDurations { get; }

    internal Histogram<double> FrameWorkDurations { get; }

    internal Histogram<double> RenderFrameDurations { get; }

    internal Histogram<double> StepDurations { get; }

    internal Histogram<double> HookDurations { get; }

    internal Histogram<double> AssetLoadDurations { get; }

    internal Histogram<double> AssetIndexDurations { get; }

    internal Histogram<double> WorldLoadDurations { get; }

    internal Counter<long> GpuUploadSizes { get; }

    internal Gauge<long> GpuPoolUsages { get; }

    internal Counter<int> GpuFlushes { get; }

    /// <summary>
    /// Creates a meter of the run, named <c>Magic.Gems.&lt;gem&gt;</c>, which the caller disposes.
    /// </summary>
    public Meter CreateMeter(string name, IEnumerable<KeyValuePair<string, object?>>? tags = null) =>
        new(new MeterOptions(name) { Tags = tags, Scope = this });

    /// <summary>
    /// Whether <paramref name="instrument"/> is of a meter of this run.
    /// </summary>
    public bool Has(Instrument instrument) => instrument.Meter.Scope == this;

    /// <summary>
    /// Writes <paramref name="value"/> in <paramref name="unit"/> as text: seconds as milliseconds and bytes as
    /// megabytes.
    /// </summary>
    /// <remarks>
    /// A count, whose unit is in braces, has no unit in the text.
    /// </remarks>
    internal static string Format(double value, string unit) =>
        unit switch
        {
            "s" => string.Create(CultureInfo.InvariantCulture, $"{value * 1000:0.###} ms"),
            "By" => string.Create(CultureInfo.InvariantCulture, $"{value / (1024 * 1024):0.#} MB"),
            "" or ['{', ..] => value.ToString("0.###", CultureInfo.InvariantCulture),
            _ => string.Create(CultureInfo.InvariantCulture, $"{value:0.###} {unit}"),
        };

    internal static string GetHookName(Hook hook) => _hookNames[(int)hook];

    internal enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
        Render,
    }
}

/// <summary>
/// Records timings into a histogram of seconds, only while something listens.
/// </summary>
public static class HistogramExtensions
{
    extension(Histogram<double> timer)
    {
        /// <summary>
        /// Gets the start time on the clock <paramref name="time"/>, to give to
        /// <see cref="RecordSince"/>: 0 while nothing listens, so nothing is recorded.
        /// </summary>
        public long Start(TimeProvider time) => timer.Enabled ? time.GetTimestamp() : 0;

        /// <summary>
        /// Records the seconds since <paramref name="startTimestamp"/> on the clock <paramref name="time"/>, tagged with
        /// <paramref name="tags"/>, unless nothing listened when it started.
        /// </summary>
        public void RecordSince(
            long startTimestamp,
            TimeProvider time,
            params ReadOnlySpan<KeyValuePair<string, object?>> tags
        )
        {
            if (startTimestamp == 0)
                return;

            timer.Record(time.GetElapsedTime(startTimestamp).TotalSeconds, tags);
        }
    }
}
