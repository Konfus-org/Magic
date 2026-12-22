using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Files;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CommandLine.Services;

/// <summary>
/// Registers and runs the commands and query subjects that the host, Core and the gems add to the console.
/// </summary>
internal sealed class Commands(
    RootCommand root,
    Command query,
    Option<string> output,
    IFileSystem files,
    IProgress<LoadProgress> progress
) : ICommandRegistrar
{
    private readonly ConcurrentQueue<Action> _added = new();

    private readonly List<ICommandPump> _pumps = [];

    private readonly RootCommand _root = root;

    private readonly Command _query = query;

    private readonly Option<string> _output = output;

    private readonly IFileSystem _files = files;

    // What a command that Run starts reports to.
    private readonly IProgress<LoadProgress> _progress = progress;

    private Task? _running;

    /// <summary>
    /// Whether a command is still running.
    /// </summary>
    public bool IsRunning => _running is { IsCompleted: false };

    /// <summary>
    /// Queues <paramref name="command"/> for the console, from any thread: a <see cref="ConsoleQuery"/> under
    /// <c>query</c>, and each other command at the top.
    /// </summary>
    public void Add(Command command) => Add(command, under: null);

    /// <summary>
    /// Queues <paramref name="command"/> under the command that the words of <paramref name="under"/> name, as
    /// <c>save</c> for <c>save settings</c>, from any thread.
    /// </summary>
    public void Add(Command command, string? under) => _added.Enqueue(() => Register(command, under));

    /// <summary>
    /// Pumps <paramref name="pump"/> once per game frame, from the next frame.
    /// </summary>
    public void AddPump(ICommandPump pump) => _added.Enqueue(() => _pumps.Add(pump));

    /// <summary>
    /// Executes the command line Magic started with, or returns why it did not run.
    /// </summary>
    /// <remarks>
    /// Only open runs a project. Each other command does its job, and then Magic exits.
    /// </remarks>
    public Result Execute(string[] commands)
    {
        RegisterAdded();
        ParseResult parsed = _root.Parse(commands);
        if (parsed.Errors.Count == 0 && parsed.Action == _root.Action)
            return Result.Failure(
                "it has no command; open a project with 'Magic open <project>', or see 'Magic --help'."
            );

        return Invoke(parsed);
    }

    /// <summary>
    /// Executes one typed command, or returns why it did not run.
    /// </summary>
    /// <remarks>
    /// A command that does not start with a verb is options, which can leave out the leading --, or the - of a
    /// one-letter option.
    /// </remarks>
    public Result Execute(string command)
    {
        string[] words = SplitWords(command);
        if (words.Length == 0)
            return Result.Success();

        RegisterAdded();
        if (
            !words[0].StartsWith('-', StringComparison.Ordinal)
            && !_root.Subcommands.Any(subcommand => subcommand.Name == words[0])
        )
            words[0] = (words[0].Length == 1 ? "-" : "--") + words[0];

        return Invoke(_root.Parse(words));
    }

    /// <summary>
    /// Runs <paramref name="work"/> as a command runs: it gets the progress of a command, and no typed line runs
    /// until it ends.
    /// </summary>
    public void Run(Func<IProgress<LoadProgress>, Task> work)
    {
        _running = work(_progress);
        _running.FireAndForget();
    }

    /// <summary>
    /// Adds the queued commands, and advances each command pump by one game frame.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failed pump is logged and removed; the other pumps and the run go on."
    )]
    public void Pump()
    {
        RegisterAdded();
        for (int i = 0; i < _pumps.Count; )
        {
            ICommandPump pump = _pumps[i];
            try
            {
                pump.Pump();
                i++;
            }
            catch (Exception ex)
            {
                Log.Error($"Command pump {pump.GetType().Name} failed and stops running: {ex}");
                _pumps.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Puts <paramref name="command"/> under <paramref name="parent"/>, below the commands that the words of
    /// <paramref name="under"/> name, making each command on the way that is not there yet.
    /// </summary>
    /// <remarks>
    /// A command that is there with no action of its own, made on the way to another, gives its subcommands to the new
    /// one. One with an action keeps its name, and the new one is not added.
    /// </remarks>
    private static void Place(Command parent, string? under, Command command)
    {
        foreach (string word in (under ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Command? next = parent.Subcommands.FirstOrDefault(sub => sub.Name == word);
            if (next is null)
            {
                next = new Command(word, "The commands under it");
                parent.Subcommands.Add(next);
            }

            parent = next;
        }

        Command? same = parent.Subcommands.FirstOrDefault(sub => sub.Name == command.Name);
        if (same is { Action: not null })
        {
            Log.Error($"The command {command.Name} was not added: the console has a command of that name.");

            return;
        }

        if (same is not null)
        {
            parent.Subcommands.Remove(same);
            foreach (Command sub in same.Subcommands.ToArray())
            {
                command.Subcommands.Add(sub);
            }
        }

        parent.Subcommands.Add(command);
    }

    /// <summary>
    /// <paramref name="command"/> in its words: a space ends a word, and a pair of quotes holds one together and goes
    /// with it, as a shell does.
    /// </summary>
    /// <remarks>
    /// A word in single quotes keeps its double quotes, so a value in JSON comes through whole:
    /// <c>set sun.scriptcontainer '[{"id":100421}]'</c>. A pair of quotes alone is an empty word, and a doubled quote
    /// inside a quoted word is one quote of the word: <c>set player.name 'it''s'</c>.
    /// </remarks>
    private static string[] SplitWords(string command)
    {
        List<string> words = [];
        StringBuilder? word = null;
        char quote = default;
        for (int i = 0; i < command.Length; i++)
        {
            char letter = command[i];
            if (letter == quote && i + 1 < command.Length && command[i + 1] == quote)
            {
                // The second quote of the pair is the letter, so the word goes on past it.
                (word ??= new()).Append(letter);
                i++;
            }
            else if (letter == quote)
                quote = default;
            else if (quote == default && letter is '"' or '\'')
            {
                // The quote starts the word, so a pair that holds nothing is an empty word.
                quote = letter;
                word ??= new();
            }
            else if (quote == default && char.IsWhiteSpace(letter))
            {
                if (word is not null)
                    words.Add(word.ToString());

                word = null;
            }
            else
                (word ??= new()).Append(letter);
        }

        if (word is not null)
            words.Add(word.ToString());

        return [.. words];
    }

    private static async Task InvokeAsync(ParseResult parsed)
    {
        using StringWriter output = new();
        using StringWriter errors = new();
        await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = errors }).ConfigureAwait(false);
        if (output.GetStringBuilder().Length > 0)
            Terminal.WriteResult(output.ToString().TrimEnd());
        if (errors.GetStringBuilder().Length > 0)
            Log.Error(errors.ToString().TrimEnd());
    }

    private void RegisterAdded()
    {
        while (TryTake(out Action? register))
        {
            register();
        }
    }

    private bool TryTake([NotNullWhen(true)] out Action? register) => _added.TryDequeue(out register);

    /// <summary>
    /// Puts <paramref name="command"/> in the console. A query prints its answer, or writes it to the file that
    /// <c>--out</c> names.
    /// </summary>
    private void Register(Command command, string? under)
    {
        if (command is not ConsoleQuery query)
        {
            Place(_root, under, command);

            return;
        }

        string what = $"The answer of query {query.Name} is in";
        query.SetAction(
            async (parsed, cancel) =>
            {
                JsonObject? answer = await query.Answer(parsed, cancel).ConfigureAwait(false);
                if (answer is not null)
                    CommandLookups.Print(_files, parsed.GetValue(_output), answer, what);
            }
        );
        Place(_query, under, query);
    }

    /// <summary>
    /// Runs <paramref name="parsed"/>, or returns why it does not run.
    /// </summary>
    /// <remarks>
    /// What it prints, such as help, goes through the terminal, so the prompt comes back under it. What it throws is
    /// logged.
    /// </remarks>
    private Result Invoke(ParseResult parsed)
    {
        if (parsed.Errors.Count > 0)
            return Result.Failure(string.Join("; ", parsed.Errors.Select(error => error.Message)));

        _running = InvokeAsync(parsed);
        _running.FireAndForget();

        return Result.Success();
    }
}
