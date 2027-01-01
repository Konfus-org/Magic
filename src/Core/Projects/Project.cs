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
    // A struct whose properties have defaults must declare it.
    public Project() { }

    public required string Name { get; init; }

    public required ImmutableArray<string> Gems { get; init; }

    /// <summary>
    /// The domain that the run loads first; none loads the default one. Its scripts and gems load what else the game
    /// needs.
    /// </summary>
    public AssetHandle<Domain> EntryPoint { get; init; }

    /// <summary>
    /// The <c>.magic</c> file that the project was read from.
    /// </summary>
    [JsonIgnore]
    public string Path { get; init; } = string.Empty;

    /// <summary>
    /// Reads the project in the <c>.magic</c> file at <paramref name="path"/>, or returns why it does not open.
    /// </summary>
    /// <remarks>
    /// The file holds only Core's types, because it says which gems run, so <paramref name="coreJson"/> is the format
    /// of Core's own types.
    /// </remarks>
    internal static Result<Project> Read(IFileSystem files, JsonFormat coreJson, string path)
    {
        Result<byte[]> bytes = files.ReadBytes(path);
        Result<Project> read = bytes.Ok ? coreJson.Read<Project>(bytes.Value) : Result.Failure(bytes.Error);
        if (!read.Ok)
            return read;

        // The user's folder of a project has the project's name, and the user's caches are in the one named Cache.
        if (read.Value.Name.Equals("Cache", StringComparison.OrdinalIgnoreCase))
            return Result.Failure($"a project cannot have the name {read.Value.Name}.");

        return Result.Success(read.Value with { Path = path });
    }

    // Projects/<name>/<name>.dll beside Magic, named for the one csproj beside the .magic file, or null.
    internal string? FindCodePath(IFileSystem files, Folders folders)
    {
        Result<string[]> csprojs = files.EnumerateFiles(IFileSystem.GetParent(Path), "*.csproj", recursive: false);
        if (csprojs is not { Ok: true, Value: [string csproj] })
            return null;

        string name = System.IO.Path.GetFileNameWithoutExtension(csproj);
        string code = IFileSystem.Combine(folders.Projects, name, name + ".dll");

        return files.FileExists(code) ? code : null;
    }
}
