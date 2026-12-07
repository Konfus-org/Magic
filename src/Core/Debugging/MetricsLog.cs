using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// Sums up what the <c>Magic.*</c> meters and .NET's <c>System.Runtime</c> measure over a time, one time or at an
/// interval.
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
/// </remarks>
internal static class MetricsLog
{
    public const string All = "all";

    /// <summary>
    /// The category of the load instruments, such as <c>magic.core.assets.load.duration</c>. Unlike others, it measures
    /// from the start of the process, because a load is over before a command can ask for it.
    /// </summary>
    public const string Load = "load";

    /// <summary>
    /// The buckets of a histogram's values, from which its 99th percentile comes: <see cref="BucketsPerOctave"/> for
    /// each doubling, from 2^-<see cref="BucketOctaves"/>/2 up. A percentile is thus within 2.2 % of the true value.
    /// </summary>
    private const int BucketsPerOctave = 32;

    private const int BucketOctaves = 48;

    /// <summary>
    /// Records the <see cref="Load"/> instruments from the start of the process; null before that.
    /// </summary>
    private static Sampler? _loads;

    /// <summary>
    /// Stops the running log; null while none runs.
    /// </summary>
    private static CancellationTokenSource? _stop;

    /// <summary>
    /// Starts to record the <see cref="Load"/> instruments until the result is disposed.
    /// </summary>
    public static IDisposable RecordLoads()
    {
        _loads = new Sampler(Load);

        return _loads;
    }

    /// <summary>
    /// Logs <paramref name="category"/> every <paramref name="everySec"/> seconds, in place of the log before. 0 stops
    /// it.
    /// </summary>
    public static void Start(string category, double everySec)
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = everySec > 0 ? new CancellationTokenSource() : null;
        if (_stop is { } stop)
            LogAsync(category, TimeSpan.FromSeconds(everySec), stop.Token).FireAndForget();

        // Each tick logs what came since the last one, until the log is cancelled.
        static async Task LogAsync(string category, TimeSpan every, CancellationToken cancel)
        {
            using Sampler sampler = new(category);
            using PeriodicTimer timer = new(every);
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false))
            {
                (double seconds, List<string> lines) = sampler.Read(isCleared: true);
                Log.Info(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Stats, {category}, over {seconds:0.#} s:\n{string.Join('\n', lines)}"
                    )
                );
            }
        }
    }

    /// <summary>
    /// Measures <paramref name="category"/> over the next <paramref name="over"/>, and gives a line for each
    /// instrument and set of tags, as a log prints it.
    /// </summary>
    public static async Task<List<string>> SampleAsync(string category, TimeSpan over, CancellationToken cancel)
    {
        // What the loads of the run so far measured, which a print does not clear.
        if (category == Load && _loads is { } loads)
            return loads.Read(isCleared: false).Lines;

        using Sampler sampler = new(category);
        await Task.Delay(over, cancel).ConfigureAwait(false);

        return sampler.Read(isCleared: true).Lines;
    }

    private static string Describe(string name, in Sum sum, double seconds)
    {
        string unit = sum.Instrument.Unit ?? string.Empty;
        string perSecond = string.Create(CultureInfo.InvariantCulture, $"{sum.Count / seconds:0.#}/s");

        return sum.Instrument switch
        {
            Histogram<double> or Histogram<float> or Histogram<long> or Histogram<int> =>
                $"{name}: {Metrics.Format(sum.Total / sum.Count, unit)}, {perSecond}, p99 {Metrics.Format(GetPercentile(sum, 0.99), unit)}, max {Metrics.Format(sum.Max, unit)}",
            Counter<double> or Counter<float> or Counter<long> or Counter<int> =>
                $"{name}: {Metrics.Format(sum.Total, unit)}, {Metrics.Format(sum.Total / seconds, unit)}/s",
            _ => $"{name}: {Metrics.Format(sum.Latest, unit)}",
        };
    }

    /// <summary>
    /// The bucket of <paramref name="value"/>: its place on a scale of <see cref="BucketsPerOctave"/> steps for each
    /// doubling. A value under or over the scale takes the first or the last bucket.
    /// </summary>
    private static int GetBucket(double value)
    {
        if (!(value > 0))
            return 0;

        double place = (Math.Log2(value) + (BucketOctaves / 2)) * BucketsPerOctave;

        return (int)Math.Clamp(place, 0, (BucketOctaves * BucketsPerOctave) - 1);
    }

    /// <summary>
    /// The value that <paramref name="part"/> of the measurements of a histogram are under: the top of the bucket that
    /// holds it, and at most the maximum.
    /// </summary>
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

    /// <summary>
    /// What one instrument measured under one set of tags since the last summary. <c>Buckets</c> counts the
    /// measurements of a histogram in each bucket, and is null for other instruments.
    /// </summary>
    private readonly record struct Sum(
        Instrument Instrument,
        int Count,
        double Total,
        double Max,
        double Latest,
        int[]? Buckets
    );

    /// <summary>
    /// Listens to one category's instruments until it is disposed, and sums up what came since the last summary.
    /// </summary>
    /// <remarks>
    /// The threads that record add each measurement to its sum under a lock, so the memory stays flat however long it
    /// listens. A histogram's sum also counts its values in buckets.
    /// </remarks>
    private sealed class Sampler : Disposable
    {
        private readonly MeterListener _listener;
        private readonly Lock _lock = new();
        private Dictionary<string, Sum> _sums = [];
        private long _sinceTimestamp = Stopwatch.GetTimestamp();

        public Sampler(string category)
        {
            _listener = Track(
                new MeterListener
                {
                    InstrumentPublished = (instrument, listening) =>
                    {
                        // The Magic.* meters and .NET's runtime, each instrument with the category as a part of its name.
                        string meter = instrument.Meter.Name;
                        bool isOurs = meter.StartsWith("Magic.", StringComparison.Ordinal) || meter == "System.Runtime";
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

        /// <summary>
        /// The seconds since the last clear or the start, and a line for each instrument and set of tags of what was
        /// measured in them. When <paramref name="isCleared"/>, it then starts from nothing: a measurement is in this
        /// read or in the next one, never lost.
        /// </summary>
        public (double Seconds, List<string> Lines) Read(bool isCleared)
        {
            _listener.RecordObservableInstruments();
            Dictionary<string, Sum> sums;
            double seconds;
            lock (_lock)
            {
                sums = isCleared ? _sums : new(_sums);
                seconds = Math.Max(Stopwatch.GetElapsedTime(_sinceTimestamp).TotalSeconds, 1e-6);
                if (isCleared)
                {
                    _sums = [];
                    _sinceTimestamp = Stopwatch.GetTimestamp();
                }
            }

            return (
                seconds,
                [
                    .. sums.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => Describe(pair.Key, pair.Value, seconds)),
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
