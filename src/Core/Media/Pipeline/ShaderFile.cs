using System.Collections.Immutable;
using System.Text;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Reads and writes a <c>.slang</c> file, whose text is the shader.
/// </summary>
internal sealed class ShaderFile : IAssetImporter<Shader>, IAssetExporter<Shader>
{
    public int Version => 0;

    public ImmutableArray<string> Extensions { get; } = [".slang"];

    public Task<Result<Shader>> ImportAsync(AssetFile file, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        ReadOnlySpan<byte> text = file.Bytes.Span;
        if (text.StartsWith(Encoding.UTF8.Preamble))
            text = text[Encoding.UTF8.Preamble.Length..];

        return Task.FromResult(Result.Success(new Shader { Text = Encoding.UTF8.GetString(text) }));
    }

    public Task<Result<ReadOnlyMemory<byte>>> ExportAsync(
        Shader asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Result.Success<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(asset.Text)));
}
