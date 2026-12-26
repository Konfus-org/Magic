using System.Collections.Immutable;
using System.CommandLine;

namespace Magic.Gem;

/// <summary>
/// What the gems of a run gave, for a gem that reads it, as the Cli gem does.
/// </summary>
/// <remarks>
/// Each list is whole when each gem is made, so read it in a hook and not in a constructor.
/// </remarks>
public sealed class StartedGems
{
    internal StartedGems(IReadOnlyList<Command> commands) => Commands = commands;

    /// <summary>
    /// Each gem that the run started, in the order that the gems were made.
    /// </summary>
    /// <remarks>
    /// It does not change after each gem is made, so any thread can read it.
    /// </remarks>
    public ImmutableArray<StartedGem> All { get; internal set; } = [];

    /// <summary>
    /// The CLI commands that the gems gave, in the order that the gems were made.
    /// </summary>
    /// <remarks>
    /// Only the game thread uses the commands. A run with no Cli gem keeps them and runs none.
    /// </remarks>
    public IReadOnlyList<Command> Commands { get; }
}
