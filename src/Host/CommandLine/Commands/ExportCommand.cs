using Magic.Assets;
using Magic.Assets.Pipeline;
using Magic.Debugging;
using Magic.Threading;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>export &lt;asset&gt; [file]</c>: loads an asset, found by its path or by its id, and writes it to a file, or to
/// the asset's own file when no file is named.
/// </summary>
/// <remarks>
/// The gem that writes the asset's type makes the file, or Core for a type that it reads itself. It holds the lines
/// after it until the file is written. The asset's own file keeps the <c>.meta</c> beside it, and so the asset keeps
/// its id: that is how a value which <c>set</c> changed goes back into the project.
/// </remarks>
internal sealed class ExportCommand(App app, AssetManager assets, CommandQueue queue)
{
    [ConsoleCommand("export", "Writes an asset, by its path or its id, to a file, or to its own file")]
    public void Export(
        [Argument("The asset's path under its project, gem or Magic, as Materials/Carpet.mat, or its id")] string asset,
        [Argument(
            "The file to write, which ends in the extension of the asset's type, as Carpet.png; the asset's own file when left out"
        )]
            string? file = null,
        [Option("--defaults", "Write each value that holds the default of its type too; without it, they are left out")]
            bool defaults = false
    )
    {
        if (!CommandLookups.IsProjectOpen(app, "export an asset of"))
            return;

        Task exporting = ExportAsync(asset, file, defaults);
        exporting.FireAndForget();
        queue.Hold(() => !exporting.IsCompleted);
    }

    private async Task ExportAsync(string asked, string? file, bool includesDefaults)
    {
        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);
        if (!found.Ok)
        {
            Log.Error($"{asked} was not exported: {found.Error}");

            return;
        }

        string into = file ?? found.Value.File;
        Result written = await assets
            .ExportAsync(found.Value.Id, into, includesDefaults, Terminal.Progress, app.Lifetime)
            .ConfigureAwait(false);
        if (written.Ok)
            Log.Info($"Exported {found.Value.Path} to {into}.");
        else
            Log.Error($"{asked} was not exported: {written.Error}");
    }
}
