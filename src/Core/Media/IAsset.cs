using System.Collections.Immutable;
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
    /// The properties that a <c>.meta</c> sets, with their defaults.
    /// </summary>
    /// <remarks>
    /// A <c>.meta</c> key that matches none is an error. Core gives the values to the type's
    /// <see cref="IAssetImporter{T}"/> as <see cref="AssetFile.Metadata"/>, and the importer copies them onto what it
    /// makes. For a type that Core reads itself, Core sets them. The type states each default, because a type with
    /// required members cannot be made to read its initializers.
    /// </remarks>
    static virtual ImmutableArray<ImportSetting> ImportSettings => [];

    /// <summary>
    /// Adds the id of each <see cref="AssetHandle{T}"/> that it holds, at any depth, to <paramref name="ids"/>: the
    /// assets that it depends on.
    /// </summary>
    /// <remarks>
    /// A type that holds a handle adds it, so that a change of the asset that it names reaches it.
    /// </remarks>
    void AddHandles(ISet<ulong> ids) { }
}
