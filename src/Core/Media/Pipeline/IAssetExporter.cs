using System.Collections.Immutable;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// A part that writes the files of one asset type: what Core looks for in each part that a gem makes.
/// </summary>
/// <remarks>
/// Implement <see cref="IAssetExporter{T}"/>, which is one. A class writes one asset type.
/// </remarks>
public interface IAssetExporter
{
    /// <summary>
    /// Makes it write the files of its type, until the subscription is disposed.
    /// </summary>
    internal Subscription RegisterWith(Assets assets);

    /// <summary>
    /// Makes the file that holds <paramref name="asset"/>, which is of the type that it writes.
    /// </summary>
    internal Task<Result<ReadOnlyMemory<byte>>> ExportAsync(
        object asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    );
}

/// <summary>
/// Writes the files of one asset type, from what the engine works with into its file format on disk.
/// </summary>
/// <remarks>
/// A gem gives one for its format as a part (<c>Provides</c> in its <c>Register</c>). Core gives it to
/// <see cref="Assets"/> when the part is made, and removes it when the run ends. One exporter writes a type to an
/// extension. It makes only the bytes: Core puts them on disk (<see cref="Assets.ExportAsync{T}"/>).
/// </remarks>
public interface IAssetExporter<T> : IAssetExporter
    where T : IAsset<T>
{
    /// <summary>
    /// The file extensions it writes, such as <c>.prefab</c>, one of which a file written must end in.
    /// </summary>
    ImmutableArray<string> Extensions { get; }

    /// <summary>
    /// Makes the file that holds <paramref name="asset"/>, or tells why it cannot.
    /// </summary>
    /// <remarks>
    /// A format of named values leaves out each value that holds the default of its type, as a person writes the
    /// file, unless <paramref name="includesDefaults"/> asks for every value. A format that has no such values, such
    /// as a picture, ignores it. It runs on a worker thread.
    /// </remarks>
    Task<Result<ReadOnlyMemory<byte>>> ExportAsync(
        T asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    );

    Subscription IAssetExporter.RegisterWith(Assets assets) => assets.RegisterExporter(this);

    Task<Result<ReadOnlyMemory<byte>>> IAssetExporter.ExportAsync(
        object asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => ExportAsync((T)asset, includesDefaults, progress, cancel);
}
