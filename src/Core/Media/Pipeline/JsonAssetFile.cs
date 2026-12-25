using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Reads and writes the files of an asset type whose file is its class as JSON, such as a material.
/// </summary>
/// <param name="json">The dialect of the run.</param>
/// <param name="extension">The extension of the type's files, such as <c>.mat</c>.</param>
internal sealed class JsonAssetFile<T>(JsonDialect json, string extension) : IAssetImporter<T>, IAssetExporter<T>
    where T : IAsset<T>
{
    public int Version => 0;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        Task.FromResult(json.Read<T>(file.Bytes.Span));

    public Task<Result<ReadOnlyMemory<byte>>> ExportAsync(
        T asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.Run(() => Write(asset, includesDefaults), cancel);

    private Result<ReadOnlyMemory<byte>> Write(T asset, bool includesDefaults)
    {
        Result<JsonElement> written = json.Write(asset, typeof(T), includesDefaults);
        if (!written.Ok)
            return Result.Failure(written.Error);

        return JsonObject.Create(written.Value) is { } made
            ? Result.Success<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(made.ToJsonString(json.Indented)))
            : Result.Failure($"a {typeof(T).Name} is not a JSON object.");
    }
}
