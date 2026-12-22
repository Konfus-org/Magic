using Magic.Projects;

namespace Magic.DebuggerLog;

/// <summary>
/// The gem that sends the log to an attached debugger.
/// </summary>
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static _ => new DebuggerOutput()).LogSink(static made => made);
}
