using Magic.Debugging;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI;

/// <summary>
/// Runs the lines of the terminal against the commands of the run, one at a time.
/// </summary>
/// <remarks>
/// The host reads the command line that Magic starts with. This runs the lines that come after it, and holds them
/// until the world has started. The end of the run cancels the command that runs. Game thread.
/// </remarks>
internal sealed class CommandRunner(AppProcess process, Commands commands, World world, ITerminal terminal, Log log)
    : Disposable
{
    // No line runs while this runs.
    private Task _running = Task.CompletedTask;

    private string _runningLine = string.Empty;

    /// <summary>
    /// Runs the next line when the world has started and the command of the line before it has ended.
    /// </summary>
    /// <remarks>
    /// It allocates nothing in a frame with no line.
    /// </remarks>
    public void Update()
    {
        if (!_running.IsCompleted || !terminal.Lines.TryPeek(out string? line))
            return;

        // The world starts after the gems are made, so its start is read here and not in the constructor. An exit
        // does not wait for it: a start that takes long, or never ends, must not hold the way out.
        if (!world.Started.IsCompleted && Commands.SplitWords(line) is not ["exit", ..])
            return;

        if (!terminal.Lines.TryRead(out _))
            return;

        _runningLine = line;
        _running = RunAsync(line);
        _running.FireAndForget(log);
    }

    // No engine thread pumps after the end of the run, so a command that waits for one never ends, also when it is
    // canceled.
    protected override void OnDispose()
    {
        if (!_running.IsCompleted)
            log.Warn($"The run ended before '{_runningLine}' did, so its answer is lost.");
    }

    // The answer goes through the terminal, so the prompt comes back under it.
    private async Task RunAsync(string line)
    {
        Result<string> answer = await commands.RunAsync(line, process.Lifetime).ConfigureAwait(false);
        if (!answer.Ok)
            log.Error(answer.Error);
        else if (answer.Value.Length > 0)
            terminal.WriteResult(answer.Value);
    }
}
