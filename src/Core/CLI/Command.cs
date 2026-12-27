using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Magic.Utils;

namespace Magic.CLI;

/// <summary>
/// A command of a run, which a person types, pipes in or sends from an editor, as <c>render-doc --frames 2</c>.
/// </summary>
/// <remarks>
/// <para>
/// The name is one word, or more for a command under another one, as <c>query vram</c>. A command under <c>query</c>
/// lets a tool read values: it takes <c>--out</c>, which writes the answer to a file.
/// </para>
/// <para>
/// The work starts on the game thread, and the next line waits until it ends. A failure goes to the log as an error,
/// and an answer goes to the terminal as JSON.
/// </para>
/// <para>
/// A command that is made with no work only holds the commands under it, as <c>new</c> holds <c>new asset</c>.
/// </para>
/// </remarks>
public sealed class Command(string name, string description)
{
    /// <summary>
    /// A command whose work can take longer than a frame.
    /// </summary>
    /// <remarks>
    /// Pass the token to what the work waits for: it is cancelled when the run ends.
    /// </remarks>
    public Command(string name, string description, Func<Arguments, CancellationToken, Task<Result<JsonObject?>>> run)
        : this(name, description) => Run = run;

    /// <summary>
    /// A command whose work ends before it returns.
    /// </summary>
    public Command(string name, string description, Func<Arguments, Result<JsonObject?>> run)
        : this(name, description, (arguments, _) => Task.FromResult(run(arguments))) { }

    /// <summary>
    /// What a command gives back when its work is done and it has no answer.
    /// </summary>
    public static Result<JsonObject?> Done { get; } = Result.Success<JsonObject?>(null);

    public string Name { get; } = name;

    /// <summary>
    /// What the command does, in one line, as <c>help</c> prints it.
    /// </summary>
    public string Description { get; } = description;

    /// <summary>
    /// What the command takes, each positional one in the order in which a line gives them.
    /// </summary>
    public ImmutableArray<Parameter> Parameters { get; init; } = [];

    // Null for a name that only holds the commands under it.
    internal Func<Arguments, CancellationToken, Task<Result<JsonObject?>>>? Run { get; }
}
