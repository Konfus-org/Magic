using System.Collections.Immutable;
using System.IO;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Scripting;
using Magic.Utils;

namespace Magic.CSharpScripting;

/// <summary>
/// Reads the C# scripts: each <c>.cs</c> file is the script type of its name, which the code of a gem declares with
/// <c>gem.Script&lt;T&gt;()</c>.
/// </summary>
/// <remarks>
/// The project compiles the file, so the importer reads only its name.
/// </remarks>
internal sealed class Importer(ScriptTypes types) : IAssetImporter<Script>
{
    public int Version => 1;

    public ImmutableArray<string> Extensions { get; } = [".cs"];

    public Task<Result<Script>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Result.Success<Script>(new CSharpScript(types, Path.GetFileNameWithoutExtension(file.Path))));

    private sealed class CSharpScript(ScriptTypes types, string name) : Script
    {
        public override Result<IScript> Create()
        {
            Result<ScriptType> type = types.Find(name);

            return type.Ok ? Result.Success(type.Value.Create()) : Result.Failure(type.Error);
        }
    }
}
