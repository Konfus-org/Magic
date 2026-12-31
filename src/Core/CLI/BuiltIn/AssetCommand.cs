using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>new asset</c>: makes a new asset file as a copy of the file of Magic's default asset of its type, gives it a
/// <c>.meta</c>, and prints the id, the path and the type that it has as an asset.
/// </summary>
internal static class AssetCommand
{
    public static Command CreateCommand(IFileSystem files, Assets assets, Threads threads)
    {
        Parameter<string> file = new(
            "file",
            "The file to make, under an asset directory of this run, as Materials/Spruce.mat: it gets the values of Magic's default asset of that extension's type and the next id free in its asset directory"
        );

        return new Command(
            "new asset",
            "Makes a new asset file with the values of Magic's default asset of its type, and prints the id, the path and the type of the asset",
            (arguments, cancel) => CreateAssetAsync(arguments.Get(file), cancel)
        )
        {
            Parameters = [file],
        };

        async Task<Result<JsonObject?>> CreateAssetAsync(string file, CancellationToken cancel)
        {
            // The copy writes over a file, and CreateSidecar keeps the .meta beside one, so a new asset over an asset
            // that exists would take every value of it away.
            if (files.FileExists(file))
            {
                return Result.Failure(
                    $"{file} was not made: there is a file there already. Name another file, or set the values of the "
                        + "asset that stands there."
                );
            }

            Result<IndexedFile> standard = assets.FindDefault(file);
            if (!standard.Ok)
                return Result.Failure($"{file} was not made: {standard.Error}");

            Result<byte[]> values = await files.ReadBytesAsync(standard.Value.File, cancel).ConfigureAwait(false);
            Result written = values.Ok
                ? await files.WriteBytesAsync(file, values.Value, cancel).ConfigureAwait(false)
                : Result.Failure(values.Error);
            await threads.Enter(EngineThread.Game);

            // The .meta is written on the game thread, where the asset directories are read again.
            if (!written.Ok)
                return Result.Failure($"{file} was not made: {written.Error}");

            Result<IndexedFile> made = assets.CreateSidecar(file, []);

            return made.Ok
                ? Result.Success<JsonObject?>(AssetQuery.Describe(made.Value))
                : Result.Failure($"{file} was written, and it is no asset: {made.Error}");
        }
    }
}
