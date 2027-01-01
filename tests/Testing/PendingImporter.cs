using System.Collections.Immutable;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// Reads each file of its extension for ever, so that a world that loads one goes on loading.
/// </summary>
public sealed class PendingImporter<T>(string extension) : IAssetImporter<T>
    where T : IAsset<T>
{
    /// <summary>
    /// Whether a load has come to this importer.
    /// </summary>
    public bool IsWaitedFor { get; private set; }

    public int Version => 1;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        IsWaitedFor = true;

        return new TaskCompletionSource<Result<T>>().Task;
    }
}
