using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;

namespace Magic.CommandLine;

/// <summary>
/// The CLI commands that Core and the gems add, for the gem that runs a CLI.
/// </summary>
/// <remarks>
/// Use it from any thread. A <see cref="CliQuery"/> goes under <c>query</c>, and each other command at the top. A run
/// with no Cli gem keeps them and runs none.
/// </remarks>
public sealed class CliCommands
{
    private readonly ConcurrentQueue<Command> _added = new();

    /// <summary>
    /// Takes the next command that was added, in the order that they were added.
    /// </summary>
    public bool TryTake([MaybeNullWhen(false)] out Command command) => _added.TryDequeue(out command);

    internal void Add(Command command) => _added.Enqueue(command);
}
