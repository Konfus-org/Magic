using System.Collections.Immutable;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Reads the files of an asset type whose file is its class as JSON, such as a material.
/// </summary>
/// <param name="json">The format of the run.</param>
/// <param name="extension">The extension of the type's files, such as <c>.mat</c>.</param>
internal sealed class JsonAssetFile<T>(JsonFormat json, string extension) : IAssetImporter<T>
    where T : IAsset<T>
{
    public int Version => 0;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        Task.FromResult(json.Read<T>(file.Bytes.Span));
}
