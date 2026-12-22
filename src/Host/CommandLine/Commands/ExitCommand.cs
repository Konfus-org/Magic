using System.CommandLine;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>exit</c>: ends the run and exits; with <c>--now</c>, exits the process at once, without ending the run.
/// </summary>
internal sealed class ExitCommand(App app)
{
    /// <summary>
    /// <c>exit</c>, which runs <see cref="Exit"/>.
    /// </summary>
    internal Command Create()
    {
        Option<bool> now = new("--now")
        {
            Description = "Exit at once, without ending the run",
            DefaultValueFactory = _ => false,
        };
        Command command = new("exit", "Ends the run and exits") { now };
        command.SetAction(parsed => Exit(parsed.GetRequiredValue(now)));

        return command;
    }

    private void Exit(bool now)
    {
        if (!now)
        {
            Log.Info("Exiting.");
            app.Exit();
            return;
        }

        Log.Info("Exiting immediately with code 0.");
        Environment.Exit(0);
    }
}
