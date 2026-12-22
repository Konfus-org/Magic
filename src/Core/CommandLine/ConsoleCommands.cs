using System.CommandLine;

namespace Magic.CommandLine;

/// <summary>
/// The console commands that Core and the gems add, for the gem that runs a console. Any thread.
/// </summary>
/// <remarks>
/// A <see cref="ConsoleQuery"/> goes under <c>query</c>, and each other command at the top. A run with no console gem
/// keeps them and runs none.
/// </remarks>
public sealed class ConsoleCommands
{
    private readonly Lock _lock = new();
    private readonly List<Command> _added = [];
    private Action<Command>? _take;

    /// <summary>
    /// Gives each command that was added to <paramref name="take"/>, and then each one that is added later, on the
    /// thread that adds it.
    /// </summary>
    public void Take(Action<Command> take)
    {
        Command[] added;
        lock (_lock)
        {
            added = [.. _added];
            _take = take;
        }

        foreach (Command command in added)
        {
            take(command);
        }
    }

    internal void Add(Command command)
    {
        Action<Command>? take;
        lock (_lock)
        {
            _added.Add(command);
            take = _take;
        }

        take?.Invoke(command);
    }
}
