using System.CommandLine;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Files;
using Magic.Threading;

namespace Magic.CommandLine;

/// <summary>
/// Makes console commands of the methods that have a <see cref="ConsoleCommandAttribute"/>, and subjects of
/// <c>query</c> of those that have a <see cref="ConsoleQueryAttribute"/>.
/// </summary>
/// <remarks>
/// Each parameter of the method is an option when it has an <see cref="OptionAttribute"/>, else an argument. The
/// command reads the value of each when it runs, and calls the method with them.
/// </remarks>
internal static class ConsoleMethods
{
    private const BindingFlags AllMethods =
        BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly MethodInfo _addOption = (
        (Func<Command, ParameterInfo, OptionAttribute, Func<ParseResult, object?>>)AddOption<object>
    ).Method.GetGenericMethodDefinition();

    private static readonly MethodInfo _addArgument = (
        (Func<Command, ParameterInfo, Func<ParseResult, object?>>)AddArgument<object>
    ).Method.GetGenericMethodDefinition();

    /// <summary>
    /// Adds each command that the methods of <paramref name="target"/> declare under <paramref name="root"/>, and each
    /// subject under <paramref name="query"/>, which prints it or writes it to the file that <paramref name="output"/>
    /// names.
    /// </summary>
    public static void Add(
        object target,
        Command root,
        Command query,
        Option<string> output,
        IFileSystem files,
        CommandQueue queue
    )
    {
        // A type gives its static methods; an object gives its own and its type's.
        (Type type, object? instance, BindingFlags flags) = target is Type statics
            ? (statics, null, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            : (target.GetType(), target, AllMethods);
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
                    instance,
                    method,
                    declared.Name,
                    declared.Description,
                    out Func<ParseResult, object?> run
                );
                command.SetAction(parsed => Start(run(parsed), queue));
                Place(root, declared.Name, command);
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
                    instance,
                    method,
                    subject.Name,
                    subject.Description,
                    out Func<ParseResult, object?> read
                );
                string what = $"The answer of query {subject.Name} is in";
                command.SetAction(parsed => Print(read(parsed), parsed.GetValue(output), what, files, queue));
                Place(query, subject.Name, command);
            }
        }
    }

    private static bool IsCommandReturn(Type type) =>
        type == typeof(void) || type.IsAssignableTo(typeof(Task)) || type == typeof(ValueTask);

    /// <summary>
    /// The command <paramref name="name"/>'s last word, with an option or an argument for each parameter of
    /// <paramref name="method"/>, and <paramref name="run"/>, which calls the method with the values that a parse
    /// gives them.
    /// </summary>
    private static Command Create(
        object? target,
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
            return method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, values, null);
        };

        return command;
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
    /// Adds the argument that <paramref name="parameter"/> is to <paramref name="command"/>, and returns what reads its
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

    /// <summary>
    /// Starts the work that a command returned: <c>wait loaded</c> waits for it.
    /// </summary>
    private static void Start(object? returned, CommandQueue queue)
    {
        Task? work = returned switch
        {
            Task task => task,
            ValueTask task => task.AsTask(),
            _ => null,
        };
        if (work is null)
            return;

        queue.ChangeWorld(work);
        work.FireAndForget();
    }

    /// <summary>
    /// Prints what a subject returned, or writes it to <paramref name="file"/>. The lines after the query wait for a
    /// subject that returned a task.
    /// </summary>
    private static void Print(object? returned, string? file, string what, IFileSystem files, CommandQueue queue)
    {
        if (returned is JsonObject now)
        {
            CommandLookups.Print(files, file, now, what);

            return;
        }

        if (returned is not Task<JsonObject?> later)
            return;

        Task printing = PrintAsync();
        printing.FireAndForget();
        queue.Hold(() => !printing.IsCompleted);

        async Task PrintAsync()
        {
            if (await later.ConfigureAwait(false) is { } json)
                CommandLookups.Print(files, file, json, what);
        }
    }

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
}
