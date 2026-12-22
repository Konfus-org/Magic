using System.CommandLine;

namespace Magic.CommandLine;

/// <summary>
/// The console of the host, which takes the commands that Core and the gems add.
/// </summary>
internal interface ICommandRegistrar
{
    /// <summary>
    /// Adds <paramref name="command"/> to the console for the rest of the run, from any thread: a
    /// <see cref="ConsoleQuery"/> under <c>query</c>, and each other command at the top.
    /// </summary>
    void Add(Command command);
}
