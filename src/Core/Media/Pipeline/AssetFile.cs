namespace Magic.Media.Pipeline;

/// <summary>
/// An asset's file as its <see cref="IAssetImporter{T}"/> is handed it.
/// </summary>
/// <param name="Id">The asset's id, which its dependencies are loaded for.</param>
/// <param name="Path">Where it is from its asset directory, with <c>/</c>: for its extension and for messages.</param>
/// <param name="Bytes">What the file holds.</param>
/// <param name="Settings">
/// Its import settings: the record of the asset type's <see cref="IAsset{TSelf}.ImportSettings"/>, as its
/// <c>.meta</c> sets it, or null for a type that takes none. Read it with <see cref="Import{TImport}"/>.
/// </param>
/// <param name="Version">
/// A hash of the file, its <c>.meta</c> and the importer's <see cref="IAssetImporter{T}.Version"/>, which changes when
/// any does: what a cache of work done on it is checked against.
/// </param>
public readonly record struct AssetFile(
    ulong Id,
    string Path,
    ReadOnlyMemory<byte> Bytes,
    object? Settings,
    ulong Version
)
{
    /// <summary>
    /// The import settings of the file, as its <c>.meta</c> sets them.
    /// </summary>
    /// <exception cref="InvalidOperationException">If the asset type's import settings are not a <typeparamref name="TImport"/>.</exception>
    public TImport Import<TImport>()
        where TImport : class =>
        Settings as TImport
        ?? throw new InvalidOperationException(
            $"{Path}'s import settings are a {Settings?.GetType().Name ?? "null"}, not a {typeof(TImport).Name}."
        );
}
