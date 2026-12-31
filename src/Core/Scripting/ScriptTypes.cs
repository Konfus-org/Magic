using System.Linq;
using Magic.Gem;
using Magic.Utils;

namespace Magic.Scripting;

/// <summary>
/// The script types that the gems of the run declare, found by the name that a file gives.
/// </summary>
/// <remarks>
/// A published game cannot search its code, so each gem names its scripts in its registration, and the gem of their
/// language finds them here. Each is kept while its gem runs. Registered on the game thread. Read on any thread.
/// </remarks>
public sealed class ScriptTypes
{
    private readonly TypeRegistry<ScriptType> _named = new("script type");

    /// <summary>
    /// Finds the one script type named <paramref name="name"/>, or says why there is none.
    /// </summary>
    public Result<ScriptType> Find(string name) => _named.Find(name);

    // The script types of the gem stay until the gem ends. Game thread.
    internal Subscription Register(string gem, IEnumerable<ScriptType> types) =>
        _named.Register(gem, types.Select(type => (type.Name, type)));
}
