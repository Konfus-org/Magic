using Magic.Projects;

namespace Magic.DebuggerLog;

/// <summary>
/// The gem that sends the log to an attached debugger.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) => gem.Provides(static _ => new DebuggerOutput());
}
