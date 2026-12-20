namespace Magic.CommandLine;

/// <summary>
/// Makes the method a console command named <paramref name="name"/>: <c>[ConsoleCommand("exit", "...")]</c> runs the
/// method when <c>exit</c> is typed. Its parameters are the command's arguments, and those with an
/// <see cref="OptionAttribute"/> are its options.
/// </summary>
/// <remarks>
/// <para>
/// Put it on a method of a part of a gem, or of the gem's entry point. Magic adds the command when the gem starts, for
/// the rest of the run. A name of more words is a subcommand: <c>"save settings"</c> is <c>settings</c> under
/// <c>save</c>.
/// </para>
/// <para>
/// The method starts on the game thread. When it returns a <see cref="Task"/> or a <see cref="ValueTask"/>, the CLI
/// waits for it to complete before it runs another command. Give the command a name that no other command has: the
/// first one that Magic adds keeps the name.
/// </para>
/// <para>
/// A command target with ongoing work can implement <see cref="ICommandPump"/> to advance it once per game frame.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConsoleCommandAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;

    public string Description { get; } = description;
}

/// <summary>
/// Makes the method a subject of <c>query</c> named <paramref name="name"/>: <c>query name</c> prints the
/// <c>JsonObject</c> that the method returns, or writes it to the file that <c>--out</c> names.
/// </summary>
/// <remarks>
/// Put it on a method of a part of a gem, or of the gem's entry point. Its parameters are as a
/// <see cref="ConsoleCommandAttribute"/> command's. The method starts on the game thread. It can return a <c>Task</c>
/// of the object, and the CLI waits for it to complete before it runs another command. A null object prints nothing:
/// the method logs why.
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConsoleQueryAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;

    public string Description { get; } = description;
}
