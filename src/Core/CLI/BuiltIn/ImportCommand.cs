using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>import &lt;file&gt; [folder] [--replace] [--meta &lt;json&gt;]</c>: copies a file into a folder of the project,
/// gives it its <c>.meta</c>, loads it one time, and prints the id, the path and the type that it has as an asset.
/// </summary>
/// <remarks>
/// A file that the project holds already gets its <c>.meta</c> where it stands, with no copy. The command completes
/// after the asset loads, so what its importer makes is cached before the next line runs.
/// </remarks>
internal static class ImportCommand
{
    /// <summary>
    /// <c>import</c>, which runs <see cref="ImportAsync"/>.
    /// </summary>
    public static Command CreateCommand(
        Project project,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        IProgress<LoadProgress> progress,
        Log log
    )
    {
        Parameter<string> file = new(
            "file",
            "The file to copy into the project; one that the project holds already gets its .meta where it stands"
        );
        Parameter<string?> folder = new(
            "folder",
            "The folder under the project that takes it, as Textures; the project's folder when left out",
            null
        );
        Parameter<bool> replace = new(
            "--replace",
            "Write over the asset of that name in the folder, which keeps its .meta and so its id; without it, a file of that name stops the import",
            false
        );
        Parameter<string?> meta = new(
            "--meta",
            "The import settings that the new asset's .meta sets, as the JSON of that .meta, as {\"usage\": \"mask\"} for a texture of data; a file that is an asset already keeps the .meta it has, and this stops the import",
            null
        );

        return new Command(
            "import",
            "Copies a file into the project as an asset, and prints the id, the path and the type of the asset",
            (arguments, cancel) =>
                ImportAsync(
                    project,
                    files,
                    json,
                    assets,
                    progress,
                    arguments.Get(file),
                    arguments.Get(folder),
                    arguments.Get(replace),
                    arguments.Get(meta),
                    log,
                    cancel
                )
        )
        {
            Parameters = [file, folder, replace, meta],
        };
    }

    private static async Task<Result<JsonObject?>> ImportAsync(
        Project project,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        IProgress<LoadProgress> progress,
        string file,
        string? folder,
        bool replace,
        string? meta,
        Log log,
        CancellationToken cancel
    )
    {
        // The import settings that --meta names, and nothing to set when it names none.
        Result<JsonObject> settings = meta is null
            ? Result.Success(new JsonObject())
            : json.Read<JsonObject>(Encoding.UTF8.GetBytes(meta));
        if (!settings.Ok)
            return Result.Failure($"{file} was not imported: --meta is no JSON object: {settings.Error}");

        // A file in the project gets its .meta where it stands, so the asset keeps the path that other files name. Its
        // path is joined to the project's folder, because a path relative to the terminal's folder names no asset.
        string projectFolder = IFileSystem.GetParent(project.Path);
        string under = Path.GetRelativePath(projectFolder, file);
        bool isInProject = !Path.IsPathRooted(under) && !under.StartsWith("..", StringComparison.Ordinal);
        Result<IndexedFile> made;
        if (isInProject)
            made = assets.CreateSidecar(IFileSystem.Combine(projectFolder, under), settings.Value);
        else
        {
            // The folder under the project takes the copy.
            string copy = IFileSystem.Combine(
                folder is null ? projectFolder : IFileSystem.Combine(projectFolder, folder),
                Path.GetFileName(file)
            );
            made = replace
                ? Replace(files, assets, file, copy, settings.Value)
                : Add(files, assets, file, copy, settings.Value);
        }

        if (!made.Ok)
            return Result.Failure($"{file} was not imported: {made.Error}");

        // Loads the new asset one time.
        Result<ImmutableArray<ulong>> loaded = await assets
            .BakeAsync(made.Value.Path, progress, cancel)
            .ConfigureAwait(false);
        if (!loaded.Ok)
            log.Error($"{made.Value.Path} was imported, but did not load: {loaded.Error}");

        return Result.Success<JsonObject?>(AssetQuery.Describe(made.Value));
    }

    // Copies the file in as an asset of its own and writes its .meta. A copy that gets no .meta is deleted again,
    // so that no file without one stays in the project.
    private static Result<IndexedFile> Add(
        IFileSystem files,
        Assets assets,
        string file,
        string copy,
        JsonObject settings
    )
    {
        if (files.FileExists(copy))
            return Result.Failure($"{copy} exists already, and --replace writes over it.");

        Result copied = Copy(files, file, copy);
        if (!copied.Ok)
            return Result.Failure(copied.Error);

        Result<IndexedFile> made = assets.CreateSidecar(copy, settings);
        if (!made.Ok)
            files.Delete(copy);

        return made;
    }

    // Writes the file over the asset of that name. The .meta beside it stays, so the asset keeps the id that every
    // file which names it holds, and CreateSidecar reads that .meta back.
    private static Result<IndexedFile> Replace(
        IFileSystem files,
        Assets assets,
        string file,
        string copy,
        JsonObject settings
    )
    {
        if (!files.FileExists(copy + IndexedFile.Sidecar))
            return Result.Failure($"there is no asset at {copy} to replace, so import it without --replace.");

        // Before the copy: the asset keeps the .meta it has, so --meta would write the settings a second time,
        // and the copy over the file would stand while the import failed.
        if (settings.Count != 0)
        {
            return Result.Failure(
                $"{copy}{IndexedFile.Sidecar} holds the import settings of {copy} already; set them in that .meta."
            );
        }

        Result copied = Copy(files, file, copy);

        return copied.Ok ? assets.CreateSidecar(copy, settings) : Result.Failure(copied.Error);
    }

    private static Result Copy(IFileSystem files, string file, string copy)
    {
        if (!files.FileExists(file))
            return Result.Failure($"there is no file at {file}.");

        Result copied = Result.FindFailure(files.CreateDirectory(IFileSystem.GetParent(copy)), files.Copy(file, copy));

        return copied.Ok ? Result.Success() : Result.Failure($"{copy} was not written: {copied.Error}");
    }
}
