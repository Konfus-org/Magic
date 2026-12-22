using System.CommandLine;
using System.Text.Json.Nodes;

namespace Magic.CommandLine;

/// <summary>
/// A subject of <c>query</c>: <c>query name</c> prints the <see cref="JsonObject"/> that <see cref="Answer"/> gives,
/// or writes it to the file that <c>--out</c> names.
/// </summary>
/// <remarks>
/// Add its arguments and options as a command's. The answer starts on the game thread, and the CLI waits for it
/// before it runs another command. A null answer prints nothing: the answer logs why.
/// </remarks>
public sealed class ConsoleQuery(
    string name,
    string description,
    Func<ParseResult, CancellationToken, Task<JsonObject?>> answer
) : Command(name, description), IEnumerable<Symbol>
{
    public ConsoleQuery(string name, string description, Func<ParseResult, JsonObject?> answer)
        : this(name, description, (parsed, _) => Task.FromResult(answer(parsed))) { }

    public Func<ParseResult, CancellationToken, Task<JsonObject?>> Answer { get; } = answer;

    // CA1010 asks a public collection for the generic interface. The collection initializer needs only Command's Add.
    public IEnumerator<Symbol> GetEnumerator() => Children.GetEnumerator();
}
