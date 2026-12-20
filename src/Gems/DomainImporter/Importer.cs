using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.DomainImporter;

/// <summary>
/// Reads <c>.domain</c> files into <see cref="Domain"/>s, each in its own folder beside its prefabs.
/// </summary>
/// <remarks>
/// Each <c>.chunk</c> file in the folder, named <c>x_y_z</c>, is that chunk, and each <c>.global</c> file is at the
/// domain's origin. The file holds the domain's settings, such as <c>chunkSize</c>, so <c>{}</c> is enough.
/// </remarks>
public sealed class Importer : IAssetImporter<Domain>
{
    private readonly Assets _assets;

    internal Importer(Assets assets) => _assets = assets;

    public ImmutableArray<string> Extensions { get; } = [".domain"];

    public int Version => 2;

    public Task<Result<Domain>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Read(file));

    private Result<Domain> Read(AssetFile file)
    {
        Result<Domain> settings = Json.Read<Domain>(file.Bytes.Span);
        if (!settings.Ok)
            return Result.Failure(settings.Error);

        float size = settings.Value.ChunkSize;
        if (!float.IsFinite(size) || size <= 0)
            return Result.Failure($"its chunkSize is {size}, not a size above 0.");

        ImmutableArray<Chunk>.Builder chunks = ImmutableArray.CreateBuilder<Chunk>();
        ImmutableArray<AssetHandle<Prefab>>.Builder globals = ImmutableArray.CreateBuilder<AssetHandle<Prefab>>();
        foreach (string path in _assets.GetNeighbors(file))
        {
            AssetHandle<Prefab> prefab = _assets.Find<Prefab>(path);
            if (prefab == AssetHandle<Prefab>.None)
                continue;

            string extension = Path.GetExtension(path);
            if (extension.Equals(".global", StringComparison.OrdinalIgnoreCase))
            {
                globals.Add(prefab);

                continue;
            }

            if (!extension.Equals(".chunk", StringComparison.OrdinalIgnoreCase))
                continue;

            if (
                Path.GetFileNameWithoutExtension(path).Split('_') is not [string xs, string ys, string zs]
                || !int.TryParse(xs, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
                || !int.TryParse(ys, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y)
                || !int.TryParse(zs, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z)
            )
                return Result.Failure($"the chunk {path} is not named x_y_z.");

            chunks.Add(new Chunk(x, y, z, prefab));
        }

        Domain domain = new()
        {
            ChunkSize = size,
            Chunks = chunks.ToImmutable(),
            Globals = globals.ToImmutable(),
        };

        return Result.Success(domain);
    }
}
