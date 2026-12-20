using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// A project as its <c>.magic</c> file describes it.
/// </summary>
public readonly record struct Project
{
    public required string Name { get; init; }

    public required ImmutableArray<string> Gems { get; init; }

    /// <summary>
    /// The domain the run opens first; none opens the default one.
    /// </summary>
    public AssetHandle<Domain> EntryPoint { get; init; }

    /// <summary>
    /// What shows while a domain replaces the world; none shows the engine's.
    /// </summary>
    public AssetHandle<Domain> LoadingScreen { get; init; }

    /// <summary>
    /// What is put at a domain's spawn as it replaces the world; none puts nothing.
    /// </summary>
    public AssetHandle<Prefab> Player { get; init; }

    /// <summary>
    /// The <c>.magic</c> file that the project was read from.
    /// </summary>
    [JsonIgnore]
    public string Path { get; init; }

    // Projects/<name>/<name>.dll beside Magic, named for the one csproj beside the .magic file, or null.
    internal string? FindCodePath(IFileSystem files)
    {
        Result<string[]> csprojs = files.EnumerateFiles(IFileSystem.GetParent(Path), "*.csproj", recursive: false);
        if (csprojs is not { Ok: true, Value: [string csproj] })
            return null;

        string name = System.IO.Path.GetFileNameWithoutExtension(csproj);
        string code = IFileSystem.Combine(AppContext.BaseDirectory, "Projects", name, name + ".dll");

        return files.FileExists(code) ? code : null;
    }
}
