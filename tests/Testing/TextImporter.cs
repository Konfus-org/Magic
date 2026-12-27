using System.Collections.Immutable;
using System.Text;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// Makes each asset of its extension from the text of its file, as the test says, or tells why it could not.
/// </summary>
/// <remarks>
/// A test of a reload needs it: a file that changed must give another asset.
/// </remarks>
public sealed class TextImporter<T>(string extension, Func<string, Result<T>> read) : IAssetImporter<T>
    where T : IAsset<T>
{
    public int Version => 1;

    public ImmutableArray<string> Extensions { get; } = [extension];

    public Task<Result<T>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        Task.FromResult(read(Encoding.UTF8.GetString(file.Bytes.Span)));
}
