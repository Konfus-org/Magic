namespace Magic.CommandLine;

/// <summary>
/// Makes the parameter of a console command an option named <paramref name="name"/>, as <c>--now</c>.
/// </summary>
/// <remarks>
/// An option that is not given has the parameter's default value. A <c>bool</c> option is true when it is given
/// alone. An array option takes each value after it, up to the next option.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class OptionAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;

    public string Description { get; } = description;
}

/// <summary>
/// Describes the parameter of a console command as an argument: a value that is typed after the command, in the order
/// of the parameters.
/// </summary>
/// <remarks>
/// A parameter that has no <see cref="OptionAttribute"/> is an argument, also without this attribute. The argument
/// has the parameter's name, or <see cref="Name"/>. A parameter with a default value can be left out, and an array
/// takes each value that is left.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ArgumentAttribute(string description) : Attribute
{
    public string Description { get; } = description;

    /// <summary>
    /// The name that help shows for the argument, when the parameter's name is not the one to show.
    /// </summary>
    public string? Name { get; init; }
}
