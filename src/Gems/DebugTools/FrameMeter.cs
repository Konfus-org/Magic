using System.Diagnostics.Metrics;
using System.Globalization;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.DebugTools;

/// <summary>
/// Reads from the meters of the run what the line of the frame rate shows: the frames that the render thread drew, and
/// the memory of the process and of the GPU.
/// </summary>
/// <remarks>
/// It listens from when it is made until it is disposed. A measurement comes on the thread that made it.
/// </remarks>
internal sealed class FrameMeter : Disposable
{
    private const double BytesPerGigabyte = 1024 * 1024 * 1024;

    // .NET's name for the RAM of the process, shared pages included.
    private const string WorkingSet = "dotnet.process.memory.working_set";

    // The end of the name of the gauge that a platform gem gives for the RAM that only this process holds.
    private const string ProcessMemory = ".process.memory.usage";

    // The end of the name of the gauge that a GPU provider gives for the memory of the GPU that it holds.
    private const string GpuMemory = ".gpu.memory.usage";

    private readonly MeterListener _listener = new();

    private readonly Lock _lock = new();

    private readonly TimeProvider _time;

    private long _readTimestamp;

    private int _frames;

    private double _framesSec;

    private long _workingSetBytes;

    private long _processBytes;

    private long _gpuBytes;

    public FrameMeter(Metrics metrics, TimeProvider time)
    {
        _time = time;
        _readTimestamp = time.GetTimestamp();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            bool isOfRun =
                metrics.Has(instrument)
                && (
                    instrument.Name == Metrics.RenderFrameDuration
                    || instrument.Name.EndsWith(ProcessMemory, StringComparison.Ordinal)
                    || instrument.Name.EndsWith(GpuMemory, StringComparison.Ordinal)
                );
            if (isOfRun || instrument.Name == WorkingSet)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>(
            (instrument, seconds, _, _) =>
            {
                if (instrument.Name != Metrics.RenderFrameDuration)
                    return;

                lock (_lock)
                {
                    _frames++;
                    _framesSec += seconds;
                }
            }
        );
        _listener.SetMeasurementEventCallback<long>(
            (instrument, bytes, _, _) =>
            {
                if (instrument.Name == WorkingSet)
                    Volatile.Write(ref _workingSetBytes, bytes);
                else if (instrument.Name.EndsWith(ProcessMemory, StringComparison.Ordinal))
                    Volatile.Write(ref _processBytes, bytes);
                else
                    Volatile.Write(ref _gpuBytes, bytes);
            }
        );
        _listener.Start();
        Track(_listener);
    }

    /// <summary>
    /// The frame rate and the memory since the last read, as <c>FPS: 59 (17.0 ms) | Memory: GPU 0.4 GB, RAM 0.9 GB</c>.
    /// </summary>
    public string ReadLine()
    {
        // The gauges that are read only when asked.
        _listener.RecordObservableInstruments();
        double seconds = _time.GetElapsedTime(_readTimestamp).TotalSeconds;
        _readTimestamp = _time.GetTimestamp();
        int frames;
        double framesSec;
        lock (_lock)
        {
            (frames, framesSec) = (_frames, _framesSec);
            (_frames, _framesSec) = (0, 0);
        }

        // The RAM of only this process where a platform gem says it, else .NET's working set.
        long process = Volatile.Read(ref _processBytes);
        long ram = process > 0 ? process : Volatile.Read(ref _workingSetBytes);
        long gpu = Volatile.Read(ref _gpuBytes);
        string gpuText = gpu > 0 ? FormatGigabytes("GPU", gpu) + ", " : string.Empty;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"FPS: {frames / Math.Max(seconds, 0.001):0} ({(frames > 0 ? framesSec / frames * 1000 : 0):0.0} ms) | Memory: {gpuText}{FormatGigabytes("RAM", ram)}"
        );
    }

    private static string FormatGigabytes(string name, long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{name} {bytes / BytesPerGigabyte:0.0} GB");
}
