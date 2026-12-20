using System.Diagnostics.Metrics;
using System.Globalization;

namespace Magic.Debugging;

/// <summary>
/// Core's meter, <c>Magic.Core</c>, its instruments and the names of its instruments and tag keys, and how a value
/// of an instrument reads as text.
/// </summary>
/// <remarks>
/// Instruments are named <c>magic.core.*</c>, and their time is in seconds.
/// </remarks>
public static class Metrics
{
    public const string FrameDuration = "magic.core.frame.duration";

    public const string FrameWorkDuration = "magic.core.frame.work.duration";

    public const string RenderFrameDuration = "magic.core.render.frame.duration";

    /// <summary>
    /// One gem's hook, tagged with <see cref="GemNameTag"/> and <see cref="HookTag"/>.
    /// </summary>
    public const string HookDuration = "magic.core.gem.hook.duration";

    /// <summary>
    /// One of Core's own steps in the run's loop, tagged with <see cref="StepTag"/>.
    /// </summary>
    public const string StepDuration = "magic.core.step.duration";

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
    /// One phase of an asset's load, tagged with <see cref="TypeTag"/> and <see cref="PhaseTag"/>.
    /// </summary>
    public const string AssetLoadDuration = "magic.core.assets.load.duration";

    /// <summary>
    /// One build of the asset index.
    /// </summary>
    public const string AssetIndexDuration = "magic.core.assets.index.duration";

    /// <summary>
    /// One phase of a world's load, save or restore, tagged with <see cref="PhaseTag"/>.
    /// </summary>
    public const string WorldLoadDuration = "magic.core.world.load.duration";

    /// <summary>
    /// The asset type that a load phase belongs to.
    /// </summary>
    public const string TypeTag = "magic.core.assets.type";

    private static readonly string[] _hookNames = Enum.GetNames<Hook>();

    internal static Meter Meter { get; } = new("Magic.Core");

    internal static Histogram<double> FrameDurations { get; } =
        Meter.CreateHistogram<double>(FrameDuration, "s", "From one frame to the next.");

    internal static Histogram<double> FrameWorkDurations { get; } =
        Meter.CreateHistogram<double>(FrameWorkDuration, "s", "The game thread's work on a frame.");

    internal static Histogram<double> RenderFrameDurations { get; } =
        Meter.CreateHistogram<double>(
            RenderFrameDuration,
            "s",
            "From one frame the render thread draws to the next, the waits for the GPU and the display among it."
        );

    internal static Histogram<double> StepDurations { get; } =
        Meter.CreateHistogram<double>(StepDuration, "s", "One step of Core's own in the run's loop.");

    internal static Histogram<double> HookDurations { get; } =
        Meter.CreateHistogram<double>(HookDuration, "s", "One gem's hook.");

    internal static Histogram<double> AssetLoadDurations { get; } =
        Meter.CreateHistogram<double>(AssetLoadDuration, "s", "One phase of an asset's load.");

    internal static Histogram<double> AssetIndexDurations { get; } =
        Meter.CreateHistogram<double>(AssetIndexDuration, "s", "One build of the asset index.");

    internal static Histogram<double> WorldLoadDurations { get; } =
        Meter.CreateHistogram<double>(WorldLoadDuration, "s", "One phase of a world's load, save or restore.");

    /// <summary>
    /// Writes <paramref name="value"/> in <paramref name="unit"/> as text: seconds as milliseconds and bytes as
    /// megabytes. A count, whose unit is in braces, has no unit in the text.
    /// </summary>
    public static string Format(double value, string unit) =>
        unit switch
        {
            "s" => string.Create(CultureInfo.InvariantCulture, $"{value * 1000:0.###} ms"),
            "By" => string.Create(CultureInfo.InvariantCulture, $"{value / (1024 * 1024):0.#} MB"),
            "" or ['{', ..] => value.ToString("0.###", CultureInfo.InvariantCulture),
            _ => string.Create(CultureInfo.InvariantCulture, $"{value:0.###} {unit}"),
        };

    internal static string HookName(Hook hook) => _hookNames[(int)hook];

    internal enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
        Render,
    }
}
