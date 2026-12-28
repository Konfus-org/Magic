namespace Magic.Scripting;

/// <summary>
/// A script type that a gem declares: its name in files, and what makes a copy of it.
/// </summary>
/// <remarks>
/// A published game cannot make a type that it knows only by name, so what makes the copy comes from the declaration.
/// </remarks>
public sealed class ScriptType
{
    private readonly Func<IScript> _create;

    internal ScriptType(string name, Func<IScript> create)
    {
        Name = name;
        _create = create;
    }

    /// <summary>
    /// The name of the script's file, with no extension: the name of its class.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Creates a new copy of the script, for one entity.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    public IScript Create() => _create();
}
