using System.Collections.Immutable;
using System.CommandLine;
using Magic.Debugging;
using Magic.Media;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>bake [path]</c>: loads one asset, each asset under a folder, or every asset, so that what the importers and
/// preprocessors make of them is cached.
/// </summary>
/// <remarks>
/// The command completes when the bake ends, so an <c>exit</c> after it leaves with full caches. It opens no domain,
/// so what only drawing makes, such as a compiled shader, is cached when a domain first draws.
/// </remarks>
internal sealed class BakeCommand(App app, Assets assets)
{
    /// <summary>
    /// <c>bake</c>, which runs <see cref="BakeAsync"/>.
    /// </summary>
    internal Command Create(IProgress<LoadProgress> progress)
    {
        Argument<string?> path = new("path")
        {
            Description =
                "An asset's path under its project, gem or Magic, as Materials/Carpet.mat, or a folder of them, as Materials; every asset when left out",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Command command = new(
            "bake",
            "Loads an asset, each asset under a folder, or every asset, so that what importers and preprocessors make is cached"
        )
        {
            path,
        };
        command.SetAction((parsed, cancel) => BakeAsync(progress, parsed.GetValue(path)));

        return command;
    }

    private async Task BakeAsync(IProgress<LoadProgress> progress, string? path)
    {
        if (!CommandLookups.IsProjectOpen(app, "bake"))
            return;

        Task<Result<ImmutableArray<ulong>>> loading = path is null
            ? assets.BakeAsync(progress, app.Lifetime)
            : assets.BakeAsync(path, progress, app.Lifetime);
        Result<ImmutableArray<ulong>> baked = await loading.ConfigureAwait(false);
        if (baked.Ok)
            Log.Info($"Baked {baked.Value.Length} assets.");
        else
            Log.Error($"Not every asset baked: {baked.Error}");
    }
}
