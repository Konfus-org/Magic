using System.Collections.Immutable;
using System.CommandLine;
using Magic.Debugging;
using Magic.Media;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>bake [path]</c>: loads one asset, each asset under a folder, or every asset, so that what the importers and
/// generators make of them is cached.
/// </summary>
/// <remarks>
/// The command completes when the bake ends, so an <c>exit</c> after it leaves with full caches. It opens no domain,
/// so what only drawing makes, such as a compiled shader, is cached when a domain first draws.
/// </remarks>
internal static class BakeCommand
{
    /// <summary>
    /// <c>bake</c>, which runs <see cref="BakeAsync"/>.
    /// </summary>
    public static Command CreateCommand(App app, Assets assets, IProgress<LoadProgress> progress, Log log)
    {
        Argument<string?> path = new("path")
        {
            Description =
                "An asset's path from the name of its project, its gem or Magic, as Samples/Materials/Carpet.mat, or a folder of them, as Samples/Materials; every asset when left out",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Command command = new(
            "bake",
            "Loads an asset, each asset under a folder, or every asset, so that what importers and generators make is cached"
        )
        {
            path,
        };
        command.SetAction((parsed, cancel) => BakeAsync(app, assets, progress, parsed.GetValue(path), log));

        return command;
    }

    private static async Task BakeAsync(App app, Assets assets, IProgress<LoadProgress> progress, string? path, Log log)
    {
        Task<Result<ImmutableArray<ulong>>> loading = path is null
            ? assets.BakeAsync(progress, app.Lifetime)
            : assets.BakeAsync(path, progress, app.Lifetime);
        Result<ImmutableArray<ulong>> baked = await loading.ConfigureAwait(false);
        if (baked.Ok)
            log.Info($"Baked {baked.Value.Length} assets.");
        else
            log.Error($"Not every asset baked: {baked.Error}");
    }
}
