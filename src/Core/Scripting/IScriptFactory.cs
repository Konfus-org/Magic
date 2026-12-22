using Magic.Media;

namespace Magic.Scripting;

/// <summary>
/// Makes copies of the scripts of one language, as an importer makes the assets of one type.
/// </summary>
/// <remarks>
/// The gem of a language registers it. The gem that runs scripts asks each factory in the order of the gems, and the
/// first copy wins. Game thread.
/// </remarks>
public interface IScriptFactory
{
    /// <summary>
    /// Makes a copy of <paramref name="script"/>, whose file is <paramref name="file"/>; null when the script is not
    /// in this factory's language.
    /// </summary>
    /// <exception cref="InvalidOperationException">The script is in this language, but no copy of it can be made.</exception>
    IScript? Create(AssetHandle<Script> script, string file);
}
