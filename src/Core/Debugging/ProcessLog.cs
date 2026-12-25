namespace Magic.Debugging;

/// <summary>
/// The one log, for the code that does not take it yet.
/// </summary>
public static class ProcessLog
{
    public static Log One { get; } = new();
}
