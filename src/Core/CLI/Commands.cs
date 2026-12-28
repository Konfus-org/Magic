using System.CommandLine;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CLI.BuiltIn;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;
using ParsedCommand = System.CommandLine.Command;

namespace Magic.CLI;

/// <summary>
/// The commands of a run, those of the gems and then Core's own, and what runs a line against them.
/// </summary>
/// <remarks>
/// It reads no terminal and writes to none. Game thread.
/// </remarks>
internal sealed class Commands(IFileSystem files, Log log)
{
    // The word that the commands which a tool reads are under. It is there from the start, so it is first in the help.
    private const string Query = "query";

    private readonly List<Registered> _commands = [new(Registration.CLI.Name, new(Query, string.Empty))];

    // Made at the first line after a command came or went, because the gems register their commands one after another.
    private RootCommand? _root;

    /// <summary>
    /// Adds the commands that <paramref name="gem"/> gives, until the subscription is disposed when the gem ends.
    /// </summary>
    /// <remarks>
    /// The first command of a name keeps it, and another one is an error.
    /// </remarks>
    public Subscription Register(string gem, IEnumerable<Command> commands)
    {
        List<Registered> added = [];
        foreach (Command command in commands)
        {
            // A command with no work can share its name: each gem names the command that its own are under.
            if (
                command.Run is not null
                && _commands.Find(other => other.Command.Run is not null && other.Command.Name == command.Name)
                    is { } first
            )
            {
                log.Error(
                    $"The command {command.Name} of {gem} was not added: more than one command is named {command.Name}: they are of {first.Gem} and {gem}."
                );

                continue;
            }

            Registered registered = new(gem, command);
            _commands.Add(registered);
            added.Add(registered);
        }

        _root = null;

        return new Subscription(() =>
        {
            _commands.RemoveAll(added.Contains);
            _root = null;
        });
    }

    /// <summary>
    /// Runs <paramref name="line"/>, and gives the text that answers it, which is empty when there is no answer, or
    /// why it failed.
    /// </summary>
    /// <remarks>
    /// A line that does not start with a command is options, which can leave out the leading --, or the - of a
    /// one-letter option. The command stops when <paramref name="cancel"/> does, and then has no answer.
    /// </remarks>
    public async Task<Result<string>> RunAsync(string line, CancellationToken cancel)
    {
        string[] words = SplitWords(line);
        if (words.Length == 0)
            return Result.Success(string.Empty);

        ParseResult parsed = Parse(words);
        if (parsed.Errors.Count > 0)
            return Result.Failure($"'{line}' was not run: {JoinErrors(parsed)}");

        using StringWriter output = new();
        using StringWriter errors = new();
        await parsed
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = errors }, cancel)
            .ConfigureAwait(false);

        return GetAnswer(output, errors);
    }

    /// <summary>
    /// Runs the command line that Magic starts with, as <see cref="RunAsync"/> runs a line.
    /// </summary>
    /// <remarks>
    /// It returns when the command ends: at launch nothing else runs yet.
    /// </remarks>
    public Result<string> Run(string[] commandLine)
    {
        ParseResult parsed = Parse([.. commandLine]);
        if (parsed.Errors.Count > 0)
            return Result.Failure(JoinErrors(parsed));

        using StringWriter output = new();
        using StringWriter errors = new();
        parsed.Invoke(new InvocationConfiguration { Output = output, Error = errors });

        return GetAnswer(output, errors);
    }

    /// <summary>
    /// The words of <paramref name="line"/>.
    /// </summary>
    /// <remarks>
    /// Quotes hold a word together as in a shell, and single quotes keep double ones, so that a value in JSON comes
    /// through whole: <c>set sun.scriptcontainer '[{"id":100421}]'</c>. A doubled quote inside a quoted word is one
    /// quote of the word: <c>set player.name 'it''s'</c>.
    /// </remarks>
    internal static string[] SplitWords(string line)
    {
        List<string> words = [];
        StringBuilder? word = null;
        char quote = default;
        for (int i = 0; i < line.Length; i++)
        {
            char letter = line[i];
            bool endsWord = quote == default && char.IsWhiteSpace(letter);
            if (endsWord && word is null)
                continue;

            if (letter == quote && i + 1 < line.Length && line[i + 1] == quote)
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

    private static string JoinErrors(ParseResult parsed) =>
        string.Join("; ", parsed.Errors.Select(error => error.Message));

    private static Result<string> GetAnswer(StringWriter output, StringWriter errors) =>
        errors.GetStringBuilder().Length > 0
            ? Result.Failure(errors.ToString().TrimEnd())
            : Result.Success(output.ToString().TrimEnd());

    // Writes the answer or the error of a command to what the parse of its line writes to. It is a method of its own
    // because VSTHRD103 refuses a synchronous write in the async action, and a write to a string never blocks.
    private static void Write(InvocationConfiguration to, Result<string> answer)
    {
        if (answer.Ok)
            to.Output.Write(answer.Value);
        else
            to.Error.Write(answer.Error);
    }

    // A first word that is no command is an option, which can leave out the leading --, or the - of a one-letter option.
    private ParseResult Parse(string[] words)
    {
        _root ??= CreateRoot();
        if (
            words.Length > 0
            && !words[0].StartsWith('-', StringComparison.Ordinal)
            && !_root.Subcommands.Any(command => command.Name == words[0])
        )
            words[0] = (words[0].Length == 1 ? "-" : "--") + words[0];

        return _root.Parse(words);
    }

    // The tree of the commands as the parser takes it.
    private RootCommand CreateRoot()
    {
        RootCommand root = new() { Description = "The CLI." };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        root.SetAction(_ => { });
        foreach ((_, Command command) in _commands)
        {
            Place(root, command);
        }

        // A name that holds no command and says nothing, as query at launch, is not in the help.
        ParsedCommand[] empty =
        [
            .. root.Subcommands.Where(static sub =>
                sub.Action is null && sub.Subcommands.Count == 0 && string.IsNullOrEmpty(sub.Description)
            ),
        ];
        foreach (ParsedCommand command in empty)
        {
            root.Subcommands.Remove(command);
        }

        return root;
    }

    // Puts command in the tree: each word of its name is a command under the word before it. A command with no name
    // is the root: what a line with no command runs, and the options of each command.
    private void Place(RootCommand root, Command command)
    {
        ParsedCommand at = root;
        foreach (string word in command.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            ParsedCommand? next = at.Subcommands.FirstOrDefault(sub => sub.Name == word);
            if (next is null)
            {
                next = new ParsedCommand(word);
                at.Add(next);
            }

            at = next;
        }

        // A command with no work of its own says what it is for only when nothing else does.
        if (command.Run is not { } run)
        {
            at.Description = string.IsNullOrEmpty(at.Description) ? command.Description : at.Description;

            return;
        }

        at.Description = command.Description;
        foreach (Parameter parameter in command.Parameters)
        {
            parameter.AddTo(at);
        }

        at.SetAction(
            async (parsed, cancel) =>
            {
                Arguments arguments = new(parsed);
                Result<JsonObject?> result = await run(arguments, cancel).ConfigureAwait(false);
                Write(
                    parsed.InvocationConfiguration,
                    result.Ok ? Print(command, arguments, result.Value) : Result.Failure(result.Error)
                );
            }
        );
    }

    // The text for answer, which is empty when there is none or when a file got it, or why the file did not get it.
    private Result<string> Print(Command command, Arguments arguments, JsonObject? answer)
    {
        if (answer is null)
            return Result.Success(string.Empty);

        // A person reads the answer of a query, so it is indented. A tool reads each other answer, as one line.
        bool isSubject = command.Name.StartsWith($"{Query} ", StringComparison.Ordinal);
        if (!isSubject && command.Name != Query)
            return Result.Success(answer.ToJsonString(JsonDialect.Core.Options));

        // The query of a path writes its file itself, because its log line says what the file holds.
        if (!isSubject || arguments.Get(QueryCommand.Output) is not { } file)
            return Result.Success(answer.ToJsonString(JsonDialect.Core.Indented));

        Result written = QueryCommand.WriteAnswer(
            files,
            JsonDialect.Core,
            file,
            answer,
            $"The answer of {command.Name} is in",
            log
        );

        return written.Ok ? Result.Success(string.Empty) : Result.Failure(written.Error);
    }

    // A command, and the gem that gave it.
    private sealed record Registered(string Gem, Command Command);
}
