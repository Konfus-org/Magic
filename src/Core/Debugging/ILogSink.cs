namespace Magic.Debugging;

/// <summary>
/// Gets each line logged, from any thread, one line at a time.
/// </summary>
/// <remarks>
/// A gem's part that has it gets each line of its run. Core ends such a part after each other part of the run, so that
/// it gets what they log as they end. The other parts are gone when it ends.
/// </remarks>
public interface ILogSink
{
    void Write(in Log.Entry line);
}
