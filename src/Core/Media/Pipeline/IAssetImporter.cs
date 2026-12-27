using System.Collections.Immutable;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// A part that reads the files of one asset type: what Core looks for in each part that a gem makes.
/// </summary>
/// <remarks>
/// Implement <see cref="IAssetImporter{T}"/>, which is one. A class reads one asset type.
/// </remarks>
public interface IAssetImporter
{
    /// <summary>
    /// Makes it read the files of its type, until the subscription is disposed.
    /// </summary>
    internal Subscription RegisterWith(Assets assets);
}

/// <summary>
/// Reads the files of one asset type, from a file format on disk into what the engine works with.
/// </summary>
/// <remarks>
/// A gem gives one for its format as a part (<c>Provides</c> in its <c>Register</c>). Core gives it to
/// <see cref="Assets"/> when the part is made, and removes it when the run ends. One importer reads a type from
/// an extension, and Core gives the importers of its own types. When an importer is also an <see cref="ICache{T}"/>,
/// Core caches what it imports by the asset's id and version, and does not call it again until the file, its
/// <c>.meta</c> or the importer's <see cref="Version"/> changes.
/// </remarks>
public interface IAssetImporter<T> : IAssetImporter
    where T : IAsset<T>
{
    /// <summary>
    /// Raised when what it makes of a file changes, so that what was cached of its assets is dirty.
    /// </summary>
    /// <remarks>
    /// It is part of each asset's version, which the importer's own cache and each generator's are checked against.
    /// </remarks>
    int Version { get; }

    /// <summary>
    /// The file extensions it reads, matched without case against the end of a file name, so <c>.png</c> also matches
    /// <c>.normal.png</c>.
    /// </summary>
    /// <remarks>
    /// A file of the type with another extension is refused before it is read.
    /// </remarks>
    ImmutableArray<string> Extensions { get; }

    /// <summary>
    /// Makes the asset that <paramref name="file"/> holds, or tells why it is not one.
    /// </summary>
    /// <remarks>
    /// Load what it is made from, such as the textures of a font's atlas or the prefabs that a prefab places, with
    /// <see cref="Assets.LoadAsync{T}(AssetHandle{T}, ulong, IProgress{LoadProgress}?, CancellationToken)"/>. Name the
    /// id of <paramref name="file"/> as the dependent, so the asset is made again when one of them changes. It runs on
    /// a worker thread, for several files at the same time.
    /// </remarks>
    Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel);

    Subscription IAssetImporter.RegisterWith(Assets assets) => assets.RegisterImporter(this);
}
