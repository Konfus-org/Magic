using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>new asset</c>: makes a new asset file with the values of Magic's default asset of its type, gives it a
/// <c>.meta</c>, and prints the id, the path and the type that it has as an asset.
/// </summary>
/// <remarks>
/// A tool that makes an asset of its own, as the Blender add-on makes a material, makes it here, then writes its
/// values with <c>set</c> and <c>export</c>: the type and the format stay Magic's.
/// </remarks>
internal static class AssetCommand
{
    /// <summary>
    /// <c>new asset</c>, which runs <see cref="CreateAssetAsync"/>.
    /// </summary>
    public static Command CreateCommand(
        App app,
        IFileSystem files,
        Assets assets,
        Threads threads,
        IProgress<LoadProgress> progress
    )
    {
        Parameter<string> file = new(
            "file",
            "The file to make, in a folder that this run reads assets from, as Materials/Spruce.mat: it gets the values of Magic's default asset of that extension's type and the next id free in its folder"
        );

        return new Command(
            "new asset",
            "Makes a new asset file with the values of Magic's default asset of its type, and prints the id, the path and the type of the asset",
            (arguments, _) => CreateAssetAsync(app, files, assets, threads, progress, arguments.Get(file))
        )
        {
            Parameters = [file],
        };
    }

    private static async Task<Result<JsonObject?>> CreateAssetAsync(
        App app,
        IFileSystem files,
        Assets assets,
        Threads threads,
        IProgress<LoadProgress> progress,
        string file
    )
    {
        // The export writes over a file, and CreateSidecar keeps the .meta beside one, so a new asset over an asset
        // that exists would take every value of it away.
        if (files.FileExists(file))
        {
            return Result.Failure(
                $"{file} was not made: there is a file there already. Name another file, or set the values of the "
                    + "asset that stands there."
            );
        }

        Result<IndexedFile> standard = assets.FindDefaultOf(file);
        if (!standard.Ok)
            return Result.Failure($"{file} was not made: {standard.Error}");

        Result written = await assets
            .ExportAsync(standard.Value.Id, file, includesDefaults: false, progress, app.Lifetime)
            .ConfigureAwait(false);
        await threads.Enter(EngineThread.Game);

        // The .meta is written on the game thread, where the asset folders are read again.
        if (!written.Ok)
            return Result.Failure($"{file} was not made: {written.Error}");

        Result<IndexedFile> made = assets.CreateSidecar(file, []);

        return made.Ok
            ? Result.Success<JsonObject?>(AssetQuery.Describe(made.Value))
            : Result.Failure($"{file} was written, and it is no asset: {made.Error}");
    }
}
