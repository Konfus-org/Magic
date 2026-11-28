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
    /// <summary>
    /// The objects added and not yet given to the console, whose methods can have a
    /// <see cref="ConsoleCommandAttribute"/> or a <see cref="ConsoleQueryAttribute"/>.
    /// </summary>
    private readonly ConcurrentQueue<object> _added = new();

    /// <summary>
    /// Gives the console the commands and the subjects of <c>query</c> that the methods of <paramref name="target"/>
    /// declare: an object's own methods and its type's static ones, or a <see cref="Type"/>'s static methods. Any
    /// thread.
    /// </summary>
    public void Add(object target) => _added.Enqueue(target);

    /// <summary>
    /// Takes the next object that was added and that the console does not hold yet; false when there is none.
    /// </summary>
    public bool TryTake([NotNullWhen(true)] out object? target) => _added.TryDequeue(out target);
}
