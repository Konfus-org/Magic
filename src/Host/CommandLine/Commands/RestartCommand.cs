using System.CommandLine;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>restart</c>: ends the run and runs the project again, on the code that is built now. The world stays where it
/// was.
/// </summary>
/// <remarks>
/// A build of a gem or of the project's code changes nothing in a run, so this is how the new build starts.
/// </remarks>
internal static class RestartCommand
{
    internal static Command Create(App app)
    {
        Command command = new("restart", "Ends the run and runs the project again on the code that is built now");
        command.SetAction(_ =>
        {
            Log.Info("Restarting.");
            app.Restart();
        });

        return command;
    }
}
