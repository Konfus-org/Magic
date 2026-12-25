using System.Collections.Immutable;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// Gives one asset for each file of its extension, as an importer gem gives what it reads.
/// </summary>
/// <remarks>
/// A test registers it as a part of a gem, so that the run has that asset with no file format.
/// </remarks>
public sealed class FixedImporter<T>(string extension, T asset) : IAssetImporter<T>
    where T : IAsset<T>
{
    public int Version => 1;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        Task.FromResult(Result.Success(asset));
}
