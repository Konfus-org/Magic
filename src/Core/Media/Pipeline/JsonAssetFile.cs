using System.Collections.Immutable;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

// Reads the files of an asset type whose file is its class as JSON, such as a material.
// json: The format of the run.
// extension: The extension of the type's files, such as .mat.
internal sealed class JsonAssetFile<T>(JsonFormat json, string extension) : IAssetImporter<T>
    where T : IAsset<T>
{
    public int Version => 0;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        Task.FromResult(json.Read<T>(file.Bytes.Span));
}
