namespace Magic.CommandLine;

/// <summary>
/// The console that a gem provides, for a gem that sends it lines from elsewhere, such as an editor.
/// </summary>
public interface IConsole
{
    /// <summary>
    /// Runs <paramref name="line"/> as a typed line, on the game thread when the command before it has ended. Any
    /// thread. The command's results go to the terminal, and a line that does not run goes to the log as an error.
    /// </summary>
    void Run(string line);
}
