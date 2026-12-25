using System.CommandLine;
using Magic.Debugging;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>export &lt;asset&gt; [file]</c>: loads an asset, found by its path or by its id, and writes it to a file, or to
/// the asset's own file when no file is named.
/// </summary>
/// <remarks>
/// The gem that writes the asset's type makes the file, or Core for a type that it reads itself. The command completes
/// after the file is written. The asset's own file keeps the <c>.meta</c> beside it, and so the asset keeps its id:
/// that is how a value which <c>set</c> changed goes back into the project.
/// </remarks>
internal static class ExportCommand
{
    /// <summary>
    /// <c>export</c>, which runs <see cref="WriteAsync"/>.
    /// </summary>
    public static Command CreateCommand(App app, Assets assets, IProgress<LoadProgress> progress, Log log)
    {
        Argument<string> asset = new("asset")
        {
            Description =
                "The asset's path from the name of its project, its gem or Magic, as Samples/Materials/Carpet.mat, or its id",
        };
        Argument<string?> file = new("file")
        {
            Description =
                "The file to write, which ends in the extension of the asset's type, as Carpet.png; the asset's own file when left out",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Option<bool> defaults = new("--defaults")
        {
            Description = "Write each value that holds the default of its type too; without it, they are left out",
        };
        Command command = new("export", "Writes an asset, by its path or its id, to a file, or to its own file")
        {
            asset,
            file,
            defaults,
        };
        command.SetAction(
            (parsed, cancel) =>
                WriteAsync(
                    app,
                    assets,
                    progress,
                    parsed.GetRequiredValue(asset),
                    parsed.GetValue(file),
                    parsed.GetValue(defaults),
                    log
                )
        );

        return command;
    }

    private static async Task WriteAsync(
        App app,
        Assets assets,
        IProgress<LoadProgress> progress,
        string asked,
        string? file,
        bool includesDefaults,
        Log log
    )
    {
        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);
        if (!found.Ok)
        {
            log.Error($"{asked} was not exported: {found.Error}");

            return;
        }

        string into = file ?? found.Value.File;
        Result written = await assets
            .ExportAsync(found.Value.Id, into, includesDefaults, progress, app.Lifetime)
            .ConfigureAwait(false);
        if (written.Ok)
            log.Info($"Exported {found.Value.Path} to {into}.");
        else
            log.Error($"{asked} was not exported: {written.Error}");
    }
}
