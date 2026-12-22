using System.Linq;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Scripting;

/// <summary>
/// The script classes and the script factories that the gems of the run registered, for the gem that runs scripts.
/// </summary>
/// <remarks>
/// Each is kept while its gem runs, and goes when the gem ends. Game thread.
/// </remarks>
public sealed class Scripts
{
    private readonly Named<Func<IScript>> _classes = new("script class");

    private readonly List<IScriptFactory> _factories = [];

    /// <summary>
    /// The factories, in the order of their gems.
    /// </summary>
    public IReadOnlyList<IScriptFactory> Factories => _factories;

    /// <summary>
    /// Makes a copy of the script class named <paramref name="name"/>, which is the name of its file, or says why
    /// there is not one class of that name.
    /// </summary>
    public Result<IScript> Make(string name)
    {
        Result<Func<IScript>> make = _classes.Find(name);

        return make.Ok ? Result.Success(make.Value()) : Result.Failure(make.Error);
    }

    /// <summary>
    /// Adds the script classes of <paramref name="gem"/> until the result is disposed.
    /// </summary>
    internal Subscription Add(string gem, IReadOnlyList<ScriptClass> classes) =>
        _classes.Add(gem, classes.Select(script => (script.Name, script.Make)));

    /// <summary>
    /// Adds <paramref name="factory"/> after the others until the result is disposed.
    /// </summary>
    internal Subscription Add(IScriptFactory factory)
    {
        _factories.Add(factory);

        return new Subscription(() => _factories.Remove(factory));
    }
}

/// <summary>
/// A script class that a gem registers: its name, and what makes a copy of it.
/// </summary>
internal sealed record ScriptClass(string Name, Func<IScript> Make);
