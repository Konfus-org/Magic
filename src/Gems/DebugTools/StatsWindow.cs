using System.Globalization;
using System.Linq;
using System.Text.Json;
using Magic.Debugging;

namespace Magic.DebugTools;

/// <summary>
/// A window of everything the meters measure, in sections that fold: CPU, GPU, Memory and Other.
/// </summary>
/// <remarks>
/// CPU holds the game thread's frame and the render thread's, with what Core and each gem spend of them. GPU holds what
/// the GPU provider says of the API and the GPU, and its frame and passes. Memory holds Core's and the process's, then
/// each gem's. Other holds the rest by meter. A histogram's row shows its mean, how many a second and its most; a
/// counter's, how much it rose and how much a second; a gauge's, its latest value. Seconds show as milliseconds and
/// bytes as megabytes (<see cref="Metrics.Format"/>). It also writes the <see cref="CounterLine"/> from the same
/// rows, and writes the sections out only when the window draws.
/// </remarks>
internal sealed class StatsWindow(IDebugUI ui)
{
    private const double BytesPerGigabyte = 1024 * 1024 * 1024;

    private const string GemMeterPrefix = "Magic.Gems.";

    private const string WorkingSet = "dotnet.process.memory.working_set";

    /// <summary>
    /// OpenTelemetry's name for the RAM the process holds, which the platform gem publishes as only this process's.
    /// </summary>
    private const string ProcessMemoryUsage = "process.memory.usage";

    private const string GpuPrefix = "gpu.";

    private const string GpuFrameDuration = "gpu.frame.duration";

    private const string MemoryUsageSuffix = "memory.usage";

    /// <summary>
    /// Core's part, in the CPU and Memory sections.
    /// </summary>
    private const string Core = "Core";

    private static readonly string[] _columns = ["Name", "Value", "Per second", "Max"];

    /// <summary>
    /// The sections, written out from <see cref="_rows"/> when the window draws after a refresh.
    /// </summary>
    private readonly List<Section> _sections = [];

    /// <summary>
    /// The rows of the last refresh.
    /// </summary>
    private IReadOnlyList<MetricRow> _rows = [];

    /// <summary>
    /// The RAM of the process and the memory of the GPU at the last refresh.
    /// </summary>
    private double _processBytes;

    private double _gpuBytes;

    /// <summary>
    /// The frame rate and the memory in use, as written out at the last refresh:
    /// <c>FPS: 59 (17.0 ms) | Memory: GPU 0.4 GB, RAM 0.9 GB</c>. The frame is the one the render thread draws.
    /// </summary>
    public string CounterLine { get; private set; } = string.Empty;

    /// <summary>
    /// Writes the counter line again from the last collection's <paramref name="rows"/>, which the window's sections
    /// are written from when it next draws.
    /// </summary>
    public void Refresh(IReadOnlyList<MetricRow> rows)
    {
        _rows = rows;
        _sections.Clear();
        double drawnPerSecond = 0;
        double drawnSec = 0;
        double privateBytes = 0;
        double workingSetBytes = 0;
        _gpuBytes = 0;
        foreach (MetricRow row in rows)
        {
            string name = StripMeter(row.Meter, row.Instrument);
            if (row.Instrument == Metrics.RenderFrameDuration)
                (drawnPerSecond, drawnSec) = (row.PerSecond, row.Value);
            else if (row.Unit == "By" && name == ProcessMemoryUsage)
                privateBytes = row.Value;
            else if (row.Unit == "By" && row.Instrument == WorkingSet)
                workingSetBytes = row.Value;
            else if (
                row.Unit == "By"
                && name.StartsWith(GpuPrefix, StringComparison.Ordinal)
                && name.EndsWith(MemoryUsageSuffix, StringComparison.Ordinal)
            )
                _gpuBytes += row.Value;
        }

        // The process's own RAM where the platform gem says it, else .NET's working set, shared pages and all.
        _processBytes = privateBytes > 0 ? privateBytes : workingSetBytes;
        string gpuCounter = _gpuBytes > 0 ? FormatGigabytes("GPU", _gpuBytes) + ", " : string.Empty;
        CounterLine = string.Create(
            CultureInfo.InvariantCulture,
            $"FPS: {drawnPerSecond:0} ({drawnSec * 1000:0.0} ms) | Memory: {gpuCounter}{FormatGigabytes("RAM", _processBytes)}"
        );
    }

    /// <summary>
    /// Draws the window while <paramref name="isOpen"/>; false once its close button is clicked.
    /// </summary>
    public bool Draw(bool isOpen)
    {
        if (!isOpen)
            return false;

        // The sections are written out from the rows when the window first draws after a refresh.
        if (_sections.Count == 0)
            WriteSections();

        ui.BeginWindow("Stats", ref isOpen, scrollable: true);
        foreach (Section section in _sections)
        {
            Draw(section, 0);
        }

        ui.EndWindow();

        return isOpen;
    }

    /// <summary>
    /// Takes the meter's prefix off <paramref name="name"/>, or the first part when the name has no such prefix.
    /// </summary>
    /// <remarks>
    /// Instruments and tags are named after their meter in snake case (<c>magic.core.</c> for <c>Magic.Core</c>).
    /// .NET's are named otherwise.
    /// </remarks>
    private static string StripMeter(string meter, string name)
    {
        string[] parts = Array.ConvertAll(meter.Split('.'), JsonNamingPolicy.SnakeCaseLower.ConvertName);
        string own = string.Join('.', parts) + ".";

        return name.StartsWith(own, StringComparison.Ordinal)
            ? name[own.Length..]
            : name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..];
    }

    private static string GetLabel(string name, in MetricRow row) =>
        row.Tags.Count == 0 ? name : $"{name} {row.TagText}";

    /// <summary>
    /// The cells of <paramref name="row"/>: its label, its value, how many a second for a histogram or how much a
    /// second for a counter, and a histogram's most.
    /// </summary>
    private static string[] ToCells(string label, in MetricRow row) =>
        [
            label,
            Metrics.Format(row.Value, row.Unit),
            row.Kind == MetricKind.Gauge ? string.Empty
            : row.Kind == MetricKind.Histogram ? string.Create(CultureInfo.InvariantCulture, $"{row.PerSecond:0.#}/s")
            : $"{Metrics.Format(row.PerSecond, row.Unit)}/s",
            row.Kind == MetricKind.Histogram ? Metrics.Format(row.Max, row.Unit) : string.Empty,
        ];

    private static string FormatGigabytes(string label, double bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{label} {bytes / BytesPerGigabyte:0.0} GB");

    /// <summary>
    /// Writes the sections out from <see cref="_rows"/>.
    /// </summary>
    private void WriteSections()
    {
        Section cpu = new("cpu", "CPU", isOpenAtStart: true);
        Section gpu = new("gpu", "GPU", isOpenAtStart: true);
        Section memory = new("memory", "Memory", isOpenAtStart: true);
        Section other = new("other", "Other", isOpenAtStart: false);
        _sections.AddRange([cpu, gpu, memory, other]);

        // Core's memory first, ahead of the gems'.
        memory.GetChild(Core);

        HashSet<string> described = [];
        double framesPerSecond = 0;
        double workSec = 0;
        double gpuSec = 0;
        foreach (MetricRow row in _rows)
        {
            string name = StripMeter(row.Meter, row.Instrument);

            // What a meter says of itself, which only the GPU provider's does: device type: discrete.
            if (described.Add(row.Meter))
                gpu.Lines.AddRange(
                    row.MeterTags.Select(tag => $"{StripMeter(row.Meter, tag.Key).Replace('.', ' ')}: {tag.Value}")
                );

            if (row.Unit == "By")
            {
                // The gem a Magic.Gems.* meter is named after, or Core for Core's and .NET's.
                Section part = memory.GetChild(
                    row.Meter.StartsWith(GemMeterPrefix, StringComparison.Ordinal)
                        ? row.Meter[GemMeterPrefix.Length..]
                        : Core
                );
                part.Rows.Add(ToCells(GetLabel(name, row), row));
                if (
                    name != ProcessMemoryUsage
                    && (name.EndsWith(MemoryUsageSuffix, StringComparison.Ordinal) || row.Instrument == WorkingSet)
                )
                {
                    part.Amount += row.Value;
                }
            }
            else if (row.Instrument is Metrics.HookDuration or Metrics.StepDuration)
            {
                // A gem's hook or a step of Core's, which add up to the time a frame takes.
                bool isHook = row.Instrument == Metrics.HookDuration;
                Section part = cpu.GetChild(isHook ? row.GetTag(Metrics.GemNameTag) : Core);
                part.Rows.Add(ToCells(row.GetTag(isHook ? Metrics.HookTag : Metrics.StepTag), row));
                part.Amount += row.Value * row.PerSecond;
            }
            else if (
                row.Instrument is Metrics.FrameDuration or Metrics.FrameWorkDuration or Metrics.RenderFrameDuration
            )
            {
                cpu.Rows.Add(ToCells(name, row));
                if (row.Instrument == Metrics.FrameDuration)
                    framesPerSecond = row.PerSecond;
                else if (row.Instrument == Metrics.FrameWorkDuration)
                    workSec = row.Value;
            }
            else if (name.StartsWith(GpuPrefix, StringComparison.Ordinal))
            {
                // Tagged, as passes are, each instrument under a header of its own.
                string own = name[GpuPrefix.Length..];
                if (row.Tags.Count == 0)
                    gpu.Rows.Add(ToCells(own, row));
                else
                    gpu.GetChild(own).Rows.Add(ToCells(row.TagText, row));

                if (name == GpuFrameDuration)
                    gpuSec = row.Value;
            }
            else
            {
                other.GetChild(row.Meter).Rows.Add(ToCells(GetLabel(name, row), row));
            }
        }

        cpu.SetLabel($"CPU: {Metrics.Format(workSec, "s")}");

        // The part that takes the most first, to find what slows a frame at a glance.
        cpu.Children.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        foreach (Section part in cpu.Children)
        {
            double perFrame = framesPerSecond > 0 ? part.Amount / framesPerSecond : 0;
            part.SetLabel($"{part.Name}: {Metrics.Format(perFrame, "s")}");
        }

        gpu.SetLabel($"GPU: {Metrics.Format(gpuSec, "s")}");
        string gpuMemory = _gpuBytes > 0 ? FormatGigabytes(", GPU", _gpuBytes) : string.Empty;
        memory.SetLabel($"Memory: {FormatGigabytes("RAM", _processBytes)}{gpuMemory}");

        // The RAM in two parts: the memory that the GC heap committed at its last collection, and the rest, which
        // native libraries and the GPU driver hold. Before the first collection, the GC has no number to give.
        double gcBytes = GC.GetGCMemoryInfo().TotalCommittedBytes;
        if (_processBytes > 0 && gcBytes > 0)
        {
            double nativeBytes = Math.Max(_processBytes - gcBytes, 0);
            memory.Lines.Add(
                $"RAM: .NET GC heap {Metrics.Format(gcBytes, "By")}, native and driver {Metrics.Format(nativeBytes, "By")}"
            );
        }

        foreach (Section part in memory.Children)
        {
            part.SetLabel(part.Amount > 0 ? $"{part.Name}: {Metrics.Format(part.Amount, "By")}" : part.Name);
        }
    }

    /// <summary>
    /// Draws <paramref name="section"/>'s header, then, while it is open, its lines, rows and sections, a step in.
    /// An empty section is left out.
    /// </summary>
    private void Draw(Section section, int depth)
    {
        if (section.Lines.Count == 0 && section.Rows.Count == 0 && section.Children.Count == 0)
            return;

        if (!ui.Header(section.Header, section.IsOpenAtStart, depth))
            return;

        foreach (string line in section.Lines)
        {
            ui.Label(line);
        }

        if (section.Rows.Count > 0)
        {
            ui.BeginTable(section.Id, _columns);
            foreach (string[] row in section.Rows)
            {
                ui.Row(row);
            }

            ui.EndTable();
        }

        foreach (Section child in section.Children)
        {
            Draw(child, depth + 1);
        }
    }

    /// <summary>
    /// A part of the window under a header: its lines, its rows, and the sections in it, which start folded.
    /// </summary>
    /// <remarks>
    /// <see cref="Amount"/> sums what its header shows: seconds a second for a part of the CPU's, bytes for memory.
    /// </remarks>
    private sealed class Section(string id, string name, bool isOpenAtStart)
    {
        public string Id { get; } = id;

        public string Name { get; } = name;

        public bool IsOpenAtStart => isOpenAtStart;

        /// <summary>
        /// What its header reads, with <see cref="Id"/> as its ImGui id, so the header keeps whether it is open as its
        /// numbers change.
        /// </summary>
        public string Header { get; private set; } = $"{name}###{id}";

        public double Amount { get; set; }

        public List<string> Lines { get; } = [];

        public List<string[]> Rows { get; } = [];

        public List<Section> Children { get; } = [];

        public void SetLabel(string label) => Header = $"{label}###{Id}";

        /// <summary>
        /// The section in this one named <paramref name="childName"/>, added the first time.
        /// </summary>
        public Section GetChild(string childName)
        {
            foreach (Section child in Children)
            {
                if (child.Name == childName)
                    return child;
            }

            Section added = new($"{Id}.{childName}", childName, isOpenAtStart: false);
            Children.Add(added);

            return added;
        }
    }
}
