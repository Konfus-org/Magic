namespace Magic.Debugging;

/// <summary>
/// Gets each line logged, from any thread, one line at a time. A gem's part that has it gets the lines while the gem
/// runs.
/// </summary>
public interface ILogSink
{
    void Write(in Log.Entry line);
}
