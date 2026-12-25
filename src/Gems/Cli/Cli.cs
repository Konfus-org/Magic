using System.CommandLine;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine;

/// <summary>
/// The CLI: the commands that a person types or pipes in, run against the <see cref="App"/>.
/// </summary>
/// <remarks>
/// The host reads the command line that Magic starts with. The CLI runs the lines that come after it, one at a time,
/// and holds them until the world has started. Only the game thread uses the tree of commands.
/// </remarks>
internal sealed class Cli : Disposable
{
    private readonly IReadOnlyList<Command> _commands;

    private readonly IFileSystem _files;

    private readonly JsonDialect _json;

    // Where a command's result and progress go.
    private readonly ITerminal _terminal;

    private readonly Log _log;

    private readonly RootCommand _root;

    private readonly Command _query;

    private readonly World _world;

    private readonly Option<string> _output = QueryCommand.CreateOutput();

    // Whether the tree holds the commands of Core and the gems.
    private bool _hasCommands;

    // No typed line runs while this runs.
    private Task _running = Task.CompletedTask;

    private string _runningLine = string.Empty;

    internal Cli(
        IReadOnlyList<Command> commands,
        Settings settings,
        IFileSystem files,
        World world,
        JsonDialect json,
        App app,
        Assets assets,
        Threads threads,
        ITerminal terminal,
        Log log
    )
    {
        _commands = commands;
        _files = files;
        _json = json;
        _world = world;
        _terminal = terminal;
        _log = log;
        _query = QueryCommand.CreateCommand(settings, files, world, json, app, assets, threads, _output, terminal, log);

        // The root holds the commands that others go under. A typed line can give an option of the root, as help,
        // without its leading --.
        _root = new("The Magic CLI.") { Subcommands = { _query } };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        _root.SetAction(_ => { });
    }

    /// <summary>
    /// Runs the next typed line when the world has started and the current command has ended.
    /// </summary>
    /// <remarks>
    /// A command that does not start with a verb is options, which can leave out the leading --, or the - of a
    /// one-letter option.
    /// </remarks>
    public void Update()
    {
        if (!_running.IsCompleted)
            return;

        // The gems after this one add their commands after its constructor ran, so the first frame reads the list, when
        // each gem is made.
        if (!_hasCommands)
        {
            foreach (Command command in _commands)
            {
                AddCommand(command);
            }

            _hasCommands = true;
        }

        // The world starts after the gems are made, so its start is read here and not in the constructor. An exit
        // does not wait for it: a start that takes long, or never ends, must not hold the way out.
        bool isExit = _terminal.Lines.TryPeek(out string? next) && SplitWords(next) is ["exit", ..];
        if (!_world.Started.IsCompleted && !isExit)
            return;

        if (!_terminal.Lines.TryRead(out string? line))
            return;

        string[] words = SplitWords(line);
        if (words.Length == 0)
            return;

        if (!words[0].StartsWith('-', StringComparison.Ordinal) && !_root.Subcommands.Any(sub => sub.Name == words[0]))
            words[0] = (words[0].Length == 1 ? "-" : "--") + words[0];

        ParseResult parsed = _root.Parse(words);
        if (parsed.Errors.Count > 0)
        {
            _log.Error($"Couldn't run '{line}': {string.Join("; ", parsed.Errors.Select(error => error.Message))}");

            return;
        }

        _runningLine = line;
        _running = InvokeAsync(parsed);
        _running.FireAndForget(_log);
    }

    // No engine thread pumps after the end of the run, so a command that waits for one never ends.
    protected override void OnDispose()
    {
        if (!_running.IsCompleted)
            _log.Warn($"The run ended before '{_runningLine}' did, so its answer is lost.");
    }

    // Quotes hold a word together as in a shell, and single quotes keep double ones, so that a value in JSON comes
    // through whole: set sun.scriptcontainer '[{"id":100421}]'. A doubled quote inside a quoted word is one quote of
    // the word: set player.name 'it''s'.
    private static string[] SplitWords(string command)
    {
        List<string> words = [];
        StringBuilder? word = null;
        char quote = default;
        for (int i = 0; i < command.Length; i++)
        {
            char letter = command[i];
            bool endsWord = quote == default && char.IsWhiteSpace(letter);
            if (endsWord && word is null)
                continue;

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
            else if (endsWord && word is not null)
            {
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

    // Puts command under parent. Two commands of one name join when at most one of them has an action, as the CLI's
    // save settings joins the save of a gem: the one with the action takes the subcommands of the other.
    private void Place(Command parent, Command command)
    {
        Command? same = parent.Subcommands.FirstOrDefault(sub => sub.Name == command.Name);
        if (same is null)
        {
            parent.Subcommands.Add(command);

            return;
        }

        if (same.Action is not null && command.Action is not null)
        {
            _log.Error($"The command {command.Name} was not added: the CLI has a command of that name.");

            return;
        }

        (Command keep, Command give) = command.Action is null ? (same, command) : (command, same);
        if (keep == command)
        {
            parent.Subcommands.Remove(same);
            parent.Subcommands.Add(command);
        }

        foreach (Command sub in give.Subcommands.ToArray())
        {
            Place(keep, sub);
        }
    }

    // What the command prints, such as help, goes through the terminal, so the prompt comes back under it. What it
    // throws is logged.
    private async Task InvokeAsync(ParseResult parsed)
    {
        using StringWriter output = new();
        using StringWriter errors = new();
        await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = errors }).ConfigureAwait(false);
        if (output.GetStringBuilder().Length > 0)
            _terminal.WriteResult(output.ToString().TrimEnd());
        if (errors.GetStringBuilder().Length > 0)
            _log.Error(errors.ToString().TrimEnd());
    }

    // Puts command in the CLI: a CliQuery under query, and each other command at the top. A query prints its answer,
    // or writes it to the file that --out names.
    private void AddCommand(Command command)
    {
        if (command is not CliQuery query)
        {
            Place(_root, command);

            return;
        }

        string what = $"The answer of query {query.Name} is in";
        query.SetAction(
            async (parsed, cancel) =>
            {
                JsonObject? answer = await query.Answer(parsed, cancel).ConfigureAwait(false);
                if (answer is not null)
                    QueryCommand.PrintAnswer(_terminal, _files, _json, parsed.GetValue(_output), answer, what, _log);
            }
        );
        Place(_query, query);
    }
}
