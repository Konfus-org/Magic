using System.Collections.Immutable;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.PrefabImporter;

// Reads .domain files into Domains. A domain file has the form of a prefab file, so the prefab importer reads it.
internal sealed class DomainImporter(Importer prefabs) : IAssetImporter<Domain>
{
    public ImmutableArray<string> Extensions { get; } = [".domain"];

    public int Version => 3;

    public async Task<Result<Domain>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<Prefab> read = await prefabs.ImportAsync(file, progress, cancel).ConfigureAwait(false);

        return read.Ok ? Result.Success(new Domain { Parts = read.Value.Parts }) : Result.Failure(read.Error);
    }
}
