using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>exit</c>: ends the run and exits; with <c>--now</c>, exits the process at once, without ending the run.
/// </summary>
internal sealed class ExitCommand(App app)
{
    [ConsoleCommand("exit", "Ends the run and exits")]
    public void Exit([Option("--now", "Exit at once, without ending the run")] bool now = false)
    {
        if (!now)
        {
            Log.Info("Exiting.");
            app.Exit();
            return;
        }

        Log.Info("Exiting immediately with code 0.");
        Log.Flush();
        Environment.Exit(0);
    }
}
