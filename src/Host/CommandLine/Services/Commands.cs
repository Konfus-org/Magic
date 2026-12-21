using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Files;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CommandLine.Services;

/// <summary>
/// Registers and runs the commands and query subjects that gems add to the console.
/// </summary>
internal sealed class Commands(
    RootCommand root,
    Command query,
    Option<string> output,
    IFileSystem files,
    IProgress<LoadProgress> progress
) : ICommandRegistrar
{
    private const BindingFlags AllMethods =
        BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly MethodInfo _addOption = (
        (Func<Command, ParameterInfo, OptionAttribute, Func<ParseResult, object?>>)AddOption<object>
    ).Method.GetGenericMethodDefinition();

    private static readonly MethodInfo _addArgument = (
        (Func<Command, ParameterInfo, Func<ParseResult, object?>>)AddArgument<object>
    ).Method.GetGenericMethodDefinition();

    private readonly ConcurrentQueue<Action> _added = new();

    private readonly List<ICommandPump> _pumps = [];

    private readonly RootCommand _root = root;

    private readonly Command _query = query;

    private readonly Option<string> _output = output;

    private readonly IFileSystem _files = files;

    // What each command that asks for a progress reports to.
    private readonly IProgress<LoadProgress> _progress = progress;

    private Task? _running;

    /// <summary>
    /// Whether a command is still running.
    /// </summary>
    public bool IsRunning => _running is { IsCompleted: false };

    /// <summary>
    /// Queues an instance for registration with the console. Instances can be given from any thread.
    /// </summary>
    public void Register<T>(T target)
        where T : class => _added.Enqueue(() => RegisterTarget(target));

    /// <summary>
    /// Queues a type's static commands and query subjects for registration with the console.
    /// </summary>
    public void Register(Type targetType) => _added.Enqueue(() => RegisterStatics(targetType));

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
    /// Registers queued targets and pumps each registered command hook once per game frame.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failed hook is logged and removed; the other hooks and the run go on."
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
    /// Adds the option that <paramref name="parameter"/> declares to <paramref name="command"/>, and returns what
    /// reads its value.
    /// </summary>
    private static Func<ParseResult, object?> AddOption<T>(
        Command command,
        ParameterInfo parameter,
        OptionAttribute declared
    )
    {
        Option<T> option = new(declared.Name)
        {
            Description = declared.Description,
            AllowMultipleArgumentsPerToken = typeof(T).IsArray,
        };
        // A default of null is the value that a parse gives what is left out anyway.
        if (parameter.DefaultValue is T standard)
            option.DefaultValueFactory = _ => standard;

        command.Options.Add(option);

        return parsed => (object?)parsed.GetValue(option) ?? Empty<T>();
    }

    /// <summary>
    /// Adds the argument that <paramref name="parameter"/> is to <paramref name="command"/> and returns what reads its
    /// value.
    /// </summary>
    private static Func<ParseResult, object?> AddArgument<T>(Command command, ParameterInfo parameter)
    {
        ArgumentAttribute? declared = parameter.GetCustomAttribute<ArgumentAttribute>();
        Argument<T> argument = new(declared?.Name ?? parameter.Name ?? "value") { Description = declared?.Description };
        if (typeof(T).IsArray)
            argument.Arity = ArgumentArity.ZeroOrMore;
        else if (parameter.HasDefaultValue)
            argument.Arity = ArgumentArity.ZeroOrOne;

        // A default of null is the value that a parse gives what is left out anyway.
        if (parameter.DefaultValue is T standard)
            argument.DefaultValueFactory = _ => standard;

        command.Arguments.Add(argument);

        return parsed => (object?)parsed.GetValue(argument) ?? Empty<T>();
    }

    /// <summary>
    /// An array of no items when <typeparamref name="T"/> is an array, so a list left out is empty; else null.
    /// </summary>
    private static Array? Empty<T>() => typeof(T).GetElementType() is { } item ? Array.CreateInstance(item, 0) : null;

    private static bool IsCommandReturn(Type type) =>
        type == typeof(void) || type.IsAssignableTo(typeof(Task)) || type == typeof(ValueTask);

    /// <summary>
    /// Puts <paramref name="command"/> under <paramref name="parent"/> at the place that the words of
    /// <paramref name="name"/> give, making each command on the way that is not there yet.
    /// </summary>
    /// <remarks>
    /// A command that is there with no action of its own, made on the way to another, gives its subcommands to the new
    /// one. One with an action keeps its name, and the new one is not added.
    /// </remarks>
    private static void Place(Command parent, string name, Command command)
    {
        string[] words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string word in words[..^1])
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
            Log.Error($"The command {name} was not added: the console has a command of that name.");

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

    /// <summary>
    /// The command <paramref name="name"/>'s last word, with an option or an argument for each parameter of
    /// <paramref name="method"/>, and <paramref name="run"/>, which calls the method with the values that a parse
    /// gives them. A parameter that is a progress gets the progress of the command.
    /// </summary>
    private Command Create(
        Func<MethodInfo, object?[], object?> invoke,
        MethodInfo method,
        string name,
        string description,
        out Func<ParseResult, object?> run
    )
    {
        Command command = new(name.Split(' ')[^1], description);
        ParameterInfo[] parameters = method.GetParameters();
        Func<ParseResult, object?>[] reads = new Func<ParseResult, object?>[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            ParameterInfo parameter = parameters[i];
            if (parameter.ParameterType == typeof(IProgress<LoadProgress>))
            {
                reads[i] = _ => _progress;
                continue;
            }

            object? added = parameter.GetCustomAttribute<OptionAttribute>() is { } option
                ? _addOption.MakeGenericMethod(parameter.ParameterType).Invoke(null, [command, parameter, option])
                : _addArgument.MakeGenericMethod(parameter.ParameterType).Invoke(null, [command, parameter]);
            reads[i] =
                added as Func<ParseResult, object?>
                ?? throw new InvalidOperationException($"{parameter.Name} of {method.Name} has no reader.");
        }

        run = parsed =>
        {
            object?[] values = new object?[reads.Length];
            for (int i = 0; i < reads.Length; i++)
            {
                values[i] = reads[i](parsed);
            }

            // What the method throws is the method's, so it goes on as it is, not wrapped.
            return invoke(method, values);
        };

        return command;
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
    /// Registers the commands and query subjects declared by <paramref name="target"/>.
    /// </summary>
    private void RegisterTarget<T>(T target)
        where T : class
    {
        if (target is ICommandPump pump)
            _pumps.Add(pump);

        RegisterMethods(
            target.GetType(),
            AllMethods,
            (method, values) => method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, values, null)
        );
    }

    private void RegisterStatics(Type targetType) =>
        RegisterMethods(
            targetType,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            (method, values) => method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, values, null)
        );

    private void RegisterMethods(Type type, BindingFlags flags, Func<MethodInfo, object?[], object?> invoke)
    {
        foreach (MethodInfo method in type.GetMethods(flags))
        {
            if (method.GetCustomAttribute<ConsoleCommandAttribute>() is { } declared)
            {
                if (!IsCommandReturn(method.ReturnType))
                {
                    Log.Error(
                        $"The command {declared.Name} was not added: {method.Name} returns {method.ReturnType.Name}, "
                            + "and a command returns nothing, a Task or a ValueTask."
                    );
                    continue;
                }

                Command command = Create(
                    invoke,
                    method,
                    declared.Name,
                    declared.Description,
                    out Func<ParseResult, object?> run
                );
                command.SetAction(async parsed =>
                {
                    switch (run(parsed))
                    {
                        case Task work:
                            await work.ConfigureAwait(false);
                            break;
                        case ValueTask work:
                            await work.ConfigureAwait(false);
                            break;
                        default:
                            break;
                    }
                });
                Place(_root, declared.Name, command);
            }
            else if (method.GetCustomAttribute<ConsoleQueryAttribute>() is { } subject)
            {
                if (method.ReturnType != typeof(JsonObject) && method.ReturnType != typeof(Task<JsonObject>))
                {
                    Log.Error(
                        $"The subject {subject.Name} of query was not added: {method.Name} returns "
                            + $"{method.ReturnType.Name}, and a subject returns a JsonObject or a Task of one."
                    );
                    continue;
                }

                Command command = Create(
                    invoke,
                    method,
                    subject.Name,
                    subject.Description,
                    out Func<ParseResult, object?> read
                );
                string what = $"The answer of query {subject.Name} is in";
                command.SetAction(async parsed =>
                {
                    JsonObject? answer = read(parsed) switch
                    {
                        JsonObject now => now,
                        Task<JsonObject> later => await later.ConfigureAwait(false),
                        _ => null,
                    };
                    if (answer is not null)
                        CommandLookups.Print(_files, parsed.GetValue(_output), answer, what);
                });
                Place(_query, subject.Name, command);
            }
        }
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
