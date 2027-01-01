using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Gem;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A run with a world in memory (<see cref="FakeEcs"/>) whose test types lines into the CLI.
/// </summary>
/// <remarks>
/// A test enters a line and reads what the command did.
/// </remarks>
public sealed class CliRun : Disposable
{
    private bool _isDone;

    /// <summary>
    /// Starts the run with the gems that <paramref name="gems"/> register.
    /// </summary>
    public CliRun(params ReadOnlySpan<Action<GemRegistration>> gems)
        : this([], gems) { }

    /// <summary>
    /// Starts the run with <paramref name="assets"/> in its project and the gems that <paramref name="gems"/>
    /// register.
    /// </summary>
    public CliRun(ImmutableArray<TestAsset> assets, params ReadOnlySpan<Action<GemRegistration>> gems)
        : this(new TestProject { Assets = assets }, gems) { }

    /// <summary>
    /// Starts the run with <paramref name="project"/> open and the gems that <paramref name="gems"/> register.
    /// </summary>
    public CliRun(TestProject project, params ReadOnlySpan<Action<GemRegistration>> gems)
    {
        Run = new TestRun(project, [FakeEcs.Register, .. gems, gem => gem.Command(_ => CreateDone())]);
        Track(Run);
    }

    public TestRun Run { get; }

    public FakeTerminal Terminal => Run.Terminal;

    /// <summary>
    /// The errors that the run logged, as a line that fails logs one.
    /// </summary>
    public IReadOnlyList<string> Errors => Run.Logged.Errors;

    /// <summary>
    /// The last result that a command wrote, as JSON.
    /// </summary>
    public JsonNode? LastResult => JsonNode.Parse(Terminal.Results[^1]);

    /// <summary>
    /// Enters <paramref name="line"/> as a typed line, and runs frames until its command ends.
    /// </summary>
    /// <remarks>
    /// The CLI runs one line at a time. So the line of a command that the run adds for this, which only sets a flag,
    /// runs when the command of <paramref name="line"/> ended.
    /// </remarks>
    public void Enter(string line)
    {
        _isDone = false;
        Terminal.Enter(line);
        Terminal.Enter("done");
        Run.UpdateUntil(() => Volatile.Read(ref _isDone));
    }

    /// <summary>
    /// The text that each row of the array <paramref name="rows"/> of the last result has under
    /// <paramref name="column"/>, in the order of the rows.
    /// </summary>
    /// <remarks>
    /// A result with no such array gives no text, and a row with no text there gives the empty text. So a test of
    /// what a query prints compares plain texts, and does not read the JSON itself.
    /// </remarks>
    public ImmutableArray<string> GetColumn(string rows, string column) =>
        [.. (LastResult?[rows] as JsonArray ?? []).Select(row => (string?)row?[column] ?? string.Empty)];

    private Command CreateDone() =>
        new(
            "done",
            "Tells the test that the line before it ended",
            _ =>
            {
                Volatile.Write(ref _isDone, true);

                return Command.Done;
            }
        );
}
