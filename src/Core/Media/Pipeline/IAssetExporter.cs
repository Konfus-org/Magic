using System.Collections.Immutable;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Writes the files of one asset type, from what the engine works with into its file format on disk.
/// </summary>
/// <remarks>
/// A gem gives one for its format with <c>Exporter</c> in its <c>Register</c>. The host gives it to
/// <see cref="Assets"/> when the gem is made, and removes it when the gem ends. One exporter writes a type. It
/// makes only the bytes: Core puts them on disk (<see cref="Assets.ExportAsync{T}"/>).
/// </remarks>
public interface IAssetExporter<T>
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
}
