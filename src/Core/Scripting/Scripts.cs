using System.Linq;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Scripting;

/// <summary>
/// The script classes that the gems of the run registered, for the gem of their language.
/// </summary>
/// <remarks>
/// Each is kept while its gem runs, and goes when the gem ends. Game thread.
/// </remarks>
public sealed class Scripts
{
    private readonly Named<Func<IScript>> _classes = new("script class");

    /// <summary>
    /// Creates a copy of the script class named <paramref name="name"/>, which is the name of its file, or says why
    /// there is not one class of that name.
    /// </summary>
    public Result<IScript> Create(string name)
    {
        Result<Func<IScript>> make = _classes.Find(name);

        return make.Ok ? Result.Success(make.Value()) : Result.Failure(make.Error);
    }

    /// <summary>
    /// Registers the script classes of <paramref name="gem"/> until the result is disposed.
    /// </summary>
    internal Subscription Register(string gem, IReadOnlyList<ScriptClass> classes) =>
        _classes.Register(gem, classes.Select(script => (script.Name, script.Create)));
}

/// <summary>
/// A script class that a gem registers: its name, and what makes a copy of it.
/// </summary>
internal sealed record ScriptClass(string Name, Func<IScript> Create);
