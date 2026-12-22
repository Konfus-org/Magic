using Magic.Media.Pipeline;

namespace Magic.Media;

/// <summary>
/// Marks a sealed class that implements this of itself as an asset type, which a <see cref="AssetHandle{T}"/> names and
/// <see cref="Assets"/> loads.
/// </summary>
/// <remarks>
/// An asset type holds what its users read, never how its file was read. The <see cref="IAssetImporter{T}"/> that a
/// gem gives for the type reads the file, or Core reads it for a type that it reads itself. Every
/// caller that loads an asset gets the same object.
/// </remarks>
public interface IAsset<TSelf>
    where TSelf : IAsset<TSelf>
{
    /// <summary>
    /// The record of the settings that a <c>.meta</c> sets, each with its default, such as <see cref="TextureImport"/>;
    /// null when the type takes none.
    /// </summary>
    /// <remarks>
    /// A <c>.meta</c> key that the record does not have is an error. Core reads the record and gives it to the type's
    /// <see cref="IAssetImporter{T}"/> (<see cref="AssetFile.Import{TImport}"/>), which makes the asset with it. The
    /// record is in the JSON context of its assembly.
    /// </remarks>
    static virtual Type? ImportSettings => null;

    /// <summary>
    /// Adds the id of each <see cref="AssetHandle{T}"/> that it holds, at any depth, to <paramref name="ids"/>: the
    /// assets that it depends on.
    /// </summary>
    /// <remarks>
    /// A type that holds a handle adds it, so that a change of the asset that it names reaches it.
    /// </remarks>
    void AddHandles(ISet<ulong> ids) { }
}
