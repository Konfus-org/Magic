using System.CommandLine;
using System.CommandLine.Parsing;

namespace Magic.CLI;

/// <summary>
/// What a line gives for the parameters of its <see cref="Command"/>.
/// </summary>
public sealed class Arguments
{
    private readonly ParseResult _parsed;

    internal Arguments(ParseResult parsed) => _parsed = parsed;

    /// <summary>
    /// The value that the line gives for <paramref name="parameter"/>, or its fallback when the line leaves it out.
    /// </summary>
    /// <exception cref="InvalidOperationException">If the command does not have the parameter.</exception>
    public T Get<T>(Parameter<T> parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        bool isGiven = _parsed.GetResult(parameter.Name) switch
        {
            OptionResult option => !option.Implicit,
            ArgumentResult argument => argument.Tokens.Count > 0,
            _ => false,
        };

        return !isGiven && parameter.Fallback is { } fallback
            ? fallback()
            : _parsed.GetRequiredValue<T>(parameter.Name);
    }
}
