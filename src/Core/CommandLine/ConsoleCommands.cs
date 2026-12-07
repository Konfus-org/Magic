using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Magic.CommandLine;

/// <summary>
/// What the gems of the run add to Magic's console: the objects whose methods are commands and subjects of
/// <c>query</c>.
/// </summary>
/// <remarks>
/// The run has one of these, made with the console, so what a gem adds lasts to the end of the run.
/// </remarks>
internal sealed class ConsoleCommands
{
    // The objects added and not yet given to the console.
    private readonly ConcurrentQueue<object> _added = new();

    // Any thread. An object gives its own methods and its type's static ones. A Type gives its static methods.
    public void Add(object target) => _added.Enqueue(target);

    public bool TryTake([NotNullWhen(true)] out object? target) => _added.TryDequeue(out target);
}
