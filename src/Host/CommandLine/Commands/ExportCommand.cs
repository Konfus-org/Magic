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
/// after the file is written. The asset's own file keeps the <c>.meta</c> beside it, and so the asset keeps its id: that
/// is how a value which <c>set</c> changed goes back into the project.
/// </remarks>
internal sealed class ExportCommand(App app, Assets assets)
{
    /// <summary>
    /// <c>export</c>, which runs <see cref="ExportAsync"/>.
    /// </summary>
    internal Command Create(IProgress<LoadProgress> progress)
    {
        Argument<string> asset = new("asset")
        {
            Description = "The asset's path under its project, gem or Magic, as Materials/Carpet.mat, or its id",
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
            DefaultValueFactory = _ => false,
        };
        Command command = new("export", "Writes an asset, by its path or its id, to a file, or to its own file")
        {
            asset,
            file,
            defaults,
        };
        command.SetAction(
            (parsed, cancel) =>
                ExportAsync(
                    progress,
                    parsed.GetRequiredValue(asset),
                    parsed.GetValue(file),
                    parsed.GetRequiredValue(defaults)
                )
        );

        return command;
    }

    private Task ExportAsync(IProgress<LoadProgress> progress, string asset, string? file, bool defaults)
    {
        if (!CommandLookups.IsProjectOpen(app, "export an asset of"))
            return Task.CompletedTask;

        return WriteAsync(asset, file, defaults, progress);
    }

    private async Task WriteAsync(string asked, string? file, bool includesDefaults, IProgress<LoadProgress> progress)
    {
        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);
        if (!found.Ok)
        {
            Log.Error($"{asked} was not exported: {found.Error}");

            return;
        }

        string into = file ?? found.Value.File;
        Result written = await assets
            .ExportAsync(found.Value.Id, into, includesDefaults, progress, app.Lifetime)
            .ConfigureAwait(false);
        if (written.Ok)
            Log.Info($"Exported {found.Value.Path} to {into}.");
        else
            Log.Error($"{asked} was not exported: {written.Error}");
    }
}
