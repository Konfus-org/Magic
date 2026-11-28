namespace Magic.CommandLine;

/// <summary>
/// Makes the method a console command named <paramref name="name"/>: <c>[ConsoleCommand("exit", "...")]</c> runs the
/// method when <c>exit</c> is typed. Its parameters are the command's arguments, and those with an
/// <see cref="OptionAttribute"/> are its options.
/// </summary>
/// <remarks>
/// <para>
/// Put it on a method of a part of a gem, or of the gem's entry point. Magic adds the command when the gem starts, for
/// the rest of the run. A name of more words is a subcommand: <c>"compile shaders"</c> is <c>shaders</c> under
/// <c>compile</c>.
/// </para>
/// <para>
/// The method runs on the game thread. When it returns a <see cref="Task"/> or a <see cref="ValueTask"/>, that is the
/// work of the command, which <c>wait loaded</c> waits for. Give the command a name that no other command has: the
/// first one that Magic adds keeps the name.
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
/// <see cref="ConsoleCommandAttribute"/> command's. It runs on the game thread. It can return a <c>Task</c> of the
/// object, and the lines after the query wait until it prints. A null object prints nothing: the method logs why.
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConsoleQueryAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;

    public string Description { get; } = description;
}
