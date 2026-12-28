using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using ParsedCommand = System.CommandLine.Command;

namespace Magic.CLI;

/// <summary>
/// One value that a <see cref="Command"/> takes. Make it as a <see cref="Parameter{T}"/>.
/// </summary>
public abstract class Parameter
{
    private protected Parameter(string name, string description)
    {
        Name = name;
        Description = description;
    }

    /// <summary>
    /// A word, as <c>file</c>, for a value that the line gives by its position, or a word after <c>--</c>, as
    /// <c>--frames</c>, for one that it gives by its name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// What the value is, in one line, as <c>help</c> prints it.
    /// </summary>
    public string Description { get; }

    /// <summary>
    /// Whether the commands under the command take it too.
    /// </summary>
    internal bool IsShared { get; init; }

    // Other names of an option, as -v for --verbosity.
    internal string[] Aliases { get; init; } = [];

    // Gives the parser's own form of the command the parameter.
    internal abstract void AddTo(ParsedCommand command);
}

/// <summary>
/// One value that a <see cref="Command"/> takes, read as a <typeparamref name="T"/>.
/// </summary>
/// <remarks>
/// A <c>string[]</c> takes each word that follows, a <c>bool</c> by name is true when the line names it, and each
/// other type takes one word.
/// </remarks>
public sealed class Parameter<T> : Parameter
{
    /// <summary>
    /// A value that each line of the command must give.
    /// </summary>
    public Parameter(string name, string description)
        : base(name, description) { }

    /// <summary>
    /// A value that a line can leave out, and then it is <paramref name="fallback"/>.
    /// </summary>
    public Parameter(string name, string description, T fallback)
        : base(name, description) => Fallback = () => fallback;

    // What the value is when the line leaves it out; null when the line must give it.
    internal Func<T>? Fallback { get; }

    // What an option does with its value before the command of the line runs; null for a value that the command reads.
    internal Action<T>? Apply { get; init; }

    internal override void AddTo(ParsedCommand command)
    {
        // Help prints each fallback that says something: not that a flag is off, or that there is no value.
        Func<ArgumentResult, T>? shown =
            Fallback is { } fallback && fallback() is not (null or false) ? _ => fallback() : null;
        bool takesMany = typeof(T) == typeof(string[]);
        if (Name.StartsWith("--", StringComparison.Ordinal))
        {
            Option<T> option = new(Name, Aliases)
            {
                Description = Description,
                Recursive = IsShared,
                Required = Fallback is null,
                AllowMultipleArgumentsPerToken = takesMany,
                DefaultValueFactory = shown,
            };
            if (Apply is { } apply)
                option.Action = new ApplyAction(parsed => apply(parsed.GetRequiredValue(option)));

            command.Add(option);

            return;
        }

        Argument<T> argument = new(Name) { Description = Description, DefaultValueFactory = shown };
        if (Fallback is not null)
            argument.Arity = takesMany ? ArgumentArity.ZeroOrMore : ArgumentArity.ZeroOrOne;

        command.Add(argument);
    }

    // It does not end the line, so the command of the line still runs after it.
    private sealed class ApplyAction(Action<ParseResult> apply) : SynchronousCommandLineAction
    {
        public override bool Terminating => false;

        public override int Invoke(ParseResult parseResult)
        {
            apply(parseResult);

            return 0;
        }
    }
}
