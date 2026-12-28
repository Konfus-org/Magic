using System.Linq;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// The log sinks of the gems of a run.
/// </summary>
/// <remarks>
/// The app makes it before each other part, so it ends last, and a sink gets each line of its run. In the same step,
/// the log starts to keep the lines for the sinks of the next run.
/// </remarks>
internal sealed class LogSinks(Log log) : Disposable
{
    private readonly List<(ILogSink Sink, Subscription Registered)> _sinks = [];

    public void Add(ILogSink sink) => _sinks.Add((sink, log.Register(sink)));

    protected override void OnDispose()
    {
        log.KeepLines(_sinks.Select(static sink => sink.Registered));
        for (int i = _sinks.Count - 1; i >= 0; i--)
        {
            (_sinks[i].Sink as IDisposable)?.Dispose();
        }
    }
}
