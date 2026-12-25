using System.CommandLine;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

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
        JsonDialect json,
        Assets assets,
        Threads threads,
        ITerminal terminal,
        IProgress<LoadProgress> progress,
        Log log
    )
    {
        Argument<string> file = new("file")
        {
            Description =
                "The file to make, in a folder that this run reads assets from, as Materials/Spruce.mat: it gets the values of Magic's default asset of that extension's type and the next id free in its folder",
        };
        Command command = new(
            "asset",
            "Makes a new asset file with the values of Magic's default asset of its type, and prints the id, the path and the type of the asset"
        )
        {
            file,
        };
        command.SetAction(
            (parsed, cancel) =>
                CreateAssetAsync(
                    app,
                    files,
                    json,
                    assets,
                    threads,
                    terminal,
                    progress,
                    parsed.GetRequiredValue(file),
                    log
                )
        );

        return command;
    }

    private static async Task CreateAssetAsync(
        App app,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        Threads threads,
        ITerminal terminal,
        IProgress<LoadProgress> progress,
        string file,
        Log log
    )
    {
        // The export writes over a file, and CreateSidecar keeps the .meta beside one, so a new asset over an asset
        // that exists would take every value of it away.
        if (files.FileExists(file))
        {
            log.Error(
                $"{file} was not made: there is a file there already. Name another file, or set the values of the "
                    + "asset that stands there."
            );

            return;
        }

        Result<IndexedFile> standard = assets.FindDefaultOf(file);
        if (!standard.Ok)
        {
            log.Error($"{file} was not made: {standard.Error}");

            return;
        }

        Result written = await assets
            .ExportAsync(standard.Value.Id, file, includesDefaults: false, progress, app.Lifetime)
            .ConfigureAwait(false);
        await threads.Enter(EngineThread.Game);

        // The .meta is written on the game thread, where the asset folders are read again.
        if (!written.Ok)
        {
            log.Error($"{file} was not made: {written.Error}");

            return;
        }

        Result<IndexedFile> made = assets.CreateSidecar(file, []);
        if (made.Ok)
            CommandLookups.PrintAsset(terminal, json, made.Value);
        else
            log.Error($"{file} was written, and it is no asset: {made.Error}");
    }
}
