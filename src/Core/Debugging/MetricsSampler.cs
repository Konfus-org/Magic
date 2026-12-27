using System.Diagnostics.Metrics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// Sums up what the meters of its run and .NET's <c>System.Runtime</c> measure over a time, one time or at an interval.
/// </summary>
/// <remarks>
/// <para>
/// It takes each instrument with the category as a part of its name, such as gpu in
/// <c>magic.gems.&lt;gem&gt;.gpu.pass.duration</c>, or each instrument for <c>all</c>. It writes a line for each set
/// of tags.
/// </para>
/// <para>
/// A histogram shows its mean, its count a second, its 99th percentile and its maximum. A counter shows its rise and
/// its rise a second. Other instruments show their latest value, each as <see cref="Metrics.Format"/> writes it. It
/// listens only while it measures.
/// </para>
/// <para>
/// The run holds it, so its log at an interval ends with the run. It listens to the loads from its start, so the run
/// makes it before anything loads. Game thread.
/// </para>
/// </remarks>
internal sealed class MetricsSampler : Disposable
{
    /// <summary>
    /// The category that has each instrument.
    /// </summary>
    public const string All = "all";

    // Unlike other categories, it measures from the start of the run: a load ends before a command can ask.
    private const string Load = "load";

    // The buckets of a histogram for each doubling. A 99th percentile is thus within 2.2 % of the true value.
    private const int BucketsPerOctave = 32;

    private const int BucketOctaves = 48;

    private readonly Metrics _metrics;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private readonly Sampler _loads;

    // Stops the log that runs, null when none does.
    private CancellationTokenSource? _stop;

    internal MetricsSampler(Metrics metrics, TimeProvider time, Log log)
    {
        _metrics = metrics;
        _time = time;
        _log = log;
        _loads = Track(new Sampler(Load, metrics, time));
        Track(Stop);
    }

    /// <summary>
    /// Logs what comes in <paramref name="category"/> each <paramref name="everySec"/> seconds, in place of the log
    /// that runs. An interval of 0 stops it.
    /// </summary>
    public void Start(string category, double everySec)
    {
        Stop();
        if (everySec <= 0)
            return;

        _stop = new CancellationTokenSource();
        LogAsync(_metrics, _time, category, TimeSpan.FromSeconds(everySec), _log, _stop.Token).FireAndForget(_log);

        // Each tick logs what came since the last one, until the log is cancelled.
        static async Task LogAsync(
            Metrics metrics,
            TimeProvider time,
            string category,
            TimeSpan every,
            Log log,
            CancellationToken cancel
        )
        {
            using Sampler sampler = new(category, metrics, time);
            using PeriodicTimer timer = new(every, time);
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false))
            {
                (double elapsedSec, List<string> lines) = sampler.Read(isCleared: true);
                log.Info(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Metrics, {category}, over {elapsedSec:0.#} s:\n{string.Join('\n', lines)}"
                    )
                );
            }
        }
    }

    /// <summary>
    /// Measures <paramref name="category"/> for the time <paramref name="over"/>, and gives one line for each
    /// instrument and set of tags, as a log prints it.
    /// </summary>
    /// <remarks>
    /// The category <c>load</c> does not wait: it gives what the loads measured since the start of the run.
    /// </remarks>
    public async Task<List<string>> SampleAsync(string category, TimeSpan over, CancellationToken cancel)
    {
        // What the loads of the run so far measured, which a print does not clear.
        if (category == Load)
            return _loads.Read(isCleared: false).Lines;

        using Sampler sampler = new(category, _metrics, _time);
        await Task.Delay(over, _time, cancel).ConfigureAwait(false);

        return sampler.Read(isCleared: true).Lines;
    }

    private static string Describe(string name, in Sum sum, double elapsedSec)
    {
        string unit = sum.Instrument.Unit ?? string.Empty;
        string perSecond = string.Create(CultureInfo.InvariantCulture, $"{sum.Count / elapsedSec:0.#}/s");

        return sum.Instrument switch
        {
            Histogram<double> or Histogram<float> or Histogram<long> or Histogram<int> =>
                $"{name}: {Metrics.Format(sum.Total / sum.Count, unit)}, {perSecond}, p99 {Metrics.Format(GetPercentile(sum, 0.99), unit)}, max {Metrics.Format(sum.Max, unit)}",
            Counter<double> or Counter<float> or Counter<long> or Counter<int> =>
                $"{name}: {Metrics.Format(sum.Total, unit)}, {Metrics.Format(sum.Total / elapsedSec, unit)}/s",
            _ => $"{name}: {Metrics.Format(sum.Latest, unit)}",
        };
    }

    private static int GetBucket(double value)
    {
        if (!(value > 0))
            return 0;

        double place = (Math.Log2(value) + (BucketOctaves / 2)) * BucketsPerOctave;

        return (int)Math.Clamp(place, 0, (BucketOctaves * BucketsPerOctave) - 1);
    }

    // The top of the bucket that holds the part, and at most the maximum.
    private static double GetPercentile(in Sum sum, double part)
    {
        if (sum.Buckets is not { } buckets)
            return sum.Max;

        double wanted = part * sum.Count;
        long seen = 0;
        for (int i = 0; i < buckets.Length; i++)
        {
            seen += buckets[i];
            if (seen >= wanted)
                return Math.Min(sum.Max, Math.Pow(2, ((i + 1.0) / BucketsPerOctave) - (BucketOctaves / 2)));
        }

        return sum.Max;
    }

    private void Stop()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
    }

    // Buckets counts the values of a histogram in each bucket, and is null for other instruments.
    private readonly record struct Sum(
        Instrument Instrument,
        int Count,
        double Total,
        double Max,
        double Latest,
        int[]? Buckets
    );

    // Adds each measurement to its sum under a lock, so the memory stays flat however long it listens.
    private sealed class Sampler : Disposable
    {
        private readonly MeterListener _listener;
        private readonly TimeProvider _time;
        private readonly Lock _lock = new();
        private Dictionary<string, Sum> _sums = [];
        private long _sinceTimestamp;

        public Sampler(string category, Metrics metrics, TimeProvider time)
        {
            _time = time;
            _sinceTimestamp = time.GetTimestamp();
            _listener = Track(
                new MeterListener
                {
                    InstrumentPublished = (instrument, listening) =>
                    {
                        // The meters of the run and .NET's runtime, each instrument with the category as a part of
                        // its name.
                        bool isOurs = metrics.Has(instrument) || instrument.Meter.Name == "System.Runtime";
                        if (isOurs && (category == All || instrument.Name.Split('.').Contains(category)))
                            listening.EnableMeasurementEvents(instrument);
                    },
                }
            );
            _listener.SetMeasurementEventCallback<double>(Record);
            _listener.SetMeasurementEventCallback<float>(Record);
            _listener.SetMeasurementEventCallback<long>(Record);
            _listener.SetMeasurementEventCallback<int>(Record);
            _listener.Start();
        }

        // When isCleared, it then starts from nothing: a measurement is in this read or in the next one, never lost.
        public (double ElapsedSec, List<string> Lines) Read(bool isCleared)
        {
            _listener.RecordObservableInstruments();
            Dictionary<string, Sum> sums;
            double elapsedSec;
            lock (_lock)
            {
                sums = isCleared ? _sums : [with(_sums)];
                elapsedSec = Math.Max(_time.GetElapsedTime(_sinceTimestamp).TotalSeconds, 1e-6);
                if (isCleared)
                {
                    _sums = [];
                    _sinceTimestamp = _time.GetTimestamp();
                }
            }

            return (
                elapsedSec,
                [
                    .. sums.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => Describe(pair.Key, pair.Value, elapsedSec)),
                ]
            );
        }

        private void Record<T>(
            Instrument instrument,
            T value,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state
        )
            where T : struct, INumberBase<T>
        {
            string key = instrument.Name;
            if (!tags.IsEmpty)
            {
                DefaultInterpolatedStringHandler text = new(0, 0, CultureInfo.InvariantCulture, stackalloc char[256]);
                text.AppendLiteral(key);
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    text.AppendLiteral(" ");
                    text.AppendFormatted(tag.Value);
                }

                key = text.ToStringAndClear();
            }

            double measured = double.CreateTruncating(value);
            lock (_lock)
            {
                if (!_sums.TryGetValue(key, out Sum sum))
                {
                    bool isHistogram =
                        instrument.GetType() is { IsGenericType: true } type
                        && type.GetGenericTypeDefinition() == typeof(Histogram<>);
                    int[]? buckets = isHistogram ? new int[BucketOctaves * BucketsPerOctave] : null;
                    sum = new Sum(instrument, 0, 0, double.MinValue, 0, buckets);
                }

                if (sum.Buckets is { } counts)
                    counts[GetBucket(measured)]++;

                _sums[key] = sum with
                {
                    Count = sum.Count + 1,
                    Total = sum.Total + measured,
                    Max = Math.Max(sum.Max, measured),
                    Latest = measured,
                };
            }
        }
    }
}
