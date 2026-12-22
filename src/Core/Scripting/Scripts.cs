using Magic.Debugging;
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
    /// <summary>
    /// What makes a copy of each script class, by the name of the class, which is that of its file.
    /// </summary>
    private readonly Dictionary<string, Func<IScript>> _classes = [with(StringComparer.Ordinal)];

    private readonly List<IScriptFactory> _factories = [];

    /// <summary>
    /// The factories, in the order of their gems.
    /// </summary>
    public IReadOnlyList<IScriptFactory> Factories => _factories;

    /// <summary>
    /// Makes a copy of the script class named <paramref name="name"/>; null when no gem registers one.
    /// </summary>
    public IScript? Make(string name) => _classes.TryGetValue(name, out Func<IScript>? make) ? make() : null;

    /// <summary>
    /// Adds the script classes of <paramref name="gem"/> until the result is disposed. A second class of a name is an
    /// error, and the first one stays.
    /// </summary>
    internal Subscription Add(string gem, IReadOnlyList<ScriptClass> classes)
    {
        List<string> added = [];
        foreach (ScriptClass script in classes)
        {
            if (_classes.TryAdd(script.Name, script.Make))
                added.Add(script.Name);
            else
                Log.Error(
                    $"Gem {gem} registers a second script class named {script.Name}. A file of that name runs the first."
                );
        }

        return new Subscription(() =>
        {
            foreach (string name in added)
            {
                _classes.Remove(name);
            }
        });
    }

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
