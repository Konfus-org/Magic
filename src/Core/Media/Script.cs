using Magic.Scripting;
using Magic.Utils;

namespace Magic.Media;

/// <summary>
/// A script: what an entity does, in the language of the file's extension, such as <c>.cs</c>.
/// </summary>
/// <remarks>
/// An entity has a script when its <see cref="Resources.Components.ScriptContainer"/> holds the handle of the script. The gem
/// of a language reads the files of its extension (<see cref="Pipeline.IAssetImporter{T}"/>) into its own class of
/// script. The gem that runs scripts loads the script and asks it for a copy for each entity that has it.
/// </remarks>
public abstract class Script : IAsset<Script>
{
    /// <summary>
    /// Makes a copy of the script for one entity, or tells why no copy can be made.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    public abstract Result<IScript> Create();
}
