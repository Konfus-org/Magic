using System.CommandLine;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.CommandLine;

/// <summary>
/// The CLI: the commands that a person types or pipes in, run against the <see cref="App"/>.
/// </summary>
/// <remarks>
/// The host reads the command line that Magic starts with. The CLI runs the lines that come after it, one at a time,
/// and holds them until the world has started. Only the game thread uses the tree of commands.
/// </remarks>
internal sealed class Cli
{
    private readonly CliCommands _added;

    private readonly IFileSystem _files;

    // Where a command's result and progress go.
    private readonly ITerminal _terminal;

    private readonly RootCommand _root;

    private readonly Command _query;

    private readonly Option<string> _output = QueryCommand.CreateOutput();

    // No typed line runs while this runs.
    private Task _running;

    internal Cli(CliCommands added, Settings settings, IFileSystem files, World world, ITerminal terminal)
    {
        _added = added;
        _files = files;
        _terminal = terminal;
        _query = QueryCommand.Create(settings, files, world, _output, terminal);

        // The root holds the commands that others go under. A typed line can give an option of the root, as help,
        // without its leading --.
        _root = new("The Magic CLI.") { Subcommands = { _query } };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        _root.SetAction(_ => { });
        _running = world.Started;
    }

    /// <summary>
    /// Runs the next typed line when the current command has ended.
    /// </summary>
    /// <remarks>
    /// A command that does not start with a verb is options, which can leave out the leading --, or the - of a
    /// one-letter option.
    /// </remarks>
    public void Update()
    {
        if (!_running.IsCompleted)
            return;

        // First the commands that the gems added, this one's too, so that the line can name them.
        while (_added.TryTake(out Command? command))
        {
            Register(command);
        }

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
            Log.Error($"Couldn't run '{line}': {string.Join("; ", parsed.Errors.Select(error => error.Message))}");

            return;
        }

        _running = InvokeAsync(parsed);
        _running.FireAndForget();
    }

    // Puts command under parent.
    // Two commands of one name join when at most one of them has an action, as the CLI's save settings
    // joins the save of a gem: the one with the action takes the subcommands of the other.
    private static void Place(Command parent, Command command)
    {
        Command? same = parent.Subcommands.FirstOrDefault(sub => sub.Name == command.Name);
        if (same is null)
        {
            parent.Subcommands.Add(command);

            return;
        }

        if (same.Action is not null && command.Action is not null)
        {
            Log.Error($"The command {command.Name} was not added: the CLI has a command of that name.");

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

    // command in its words: a space ends a word, and a pair of quotes holds one together and goes
    // with it, as a shell does.
    // A word in single quotes keeps its double quotes, so a value in JSON comes through whole:
    // set sun.scriptcontainer '[{"id":100421}]'. A pair of quotes alone is an empty word, and a doubled quote
    // inside a quoted word is one quote of the word: set player.name 'it''s'.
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
            Log.Error(errors.ToString().TrimEnd());
    }

    // Puts command in the CLI: a CliQuery under query, and each other command at the top. A query prints its answer,
    // or writes it to the file that --out names.
    private void Register(Command command)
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
                    CommandLookups.Print(_terminal, _files, parsed.GetValue(_output), answer, what);
            }
        );
        Place(_query, query);
    }
}
