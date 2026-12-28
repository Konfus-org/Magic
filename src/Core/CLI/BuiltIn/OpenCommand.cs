using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>open</c>: runs the project at a path and ends the run of any other, or opens a domain of the running project,
/// by its path, its id or its name, in place of the world.
/// </summary>
/// <remarks>
/// For a domain, it holds <c>wait loaded</c> while the domain comes.
/// </remarks>
internal static class OpenCommand
{
    /// <summary>
    /// <c>open</c>, which runs <see cref="OpenAsync"/>.
    /// </summary>
    public static Command CreateCommand(
        AppProcess process,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress
    )
    {
        Parameter<string> project = new(
            "project",
            "The .magic file to run; or the path, the id or the name of a domain of the running project"
        );

        return new Command(
            "open",
            "Opens the project at the given path and runs it, ending the run of any other; or opens a domain of the running project in place of the world",
            (arguments, cancel) =>
                OpenAsync(process, files, json, assets, world, progress, arguments.Get(project), cancel)
        )
        {
            Parameters = [project],
        };
    }

    // The task ends when a domain is open, which wait loaded waits for. A project that won't read is an error, and
    // whatever runs goes on.
    private static async Task<Result<JsonObject?>> OpenAsync(
        AppProcess process,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress,
        string project,
        CancellationToken cancel
    )
    {
        Result<AssetHandle<Domain>> domain = CommandLookups.FindAsset<Domain>(assets, project);
        if (domain.Ok)
        {
            Result opened = await world.OpenAsync(domain.Value, progress, cancel).ConfigureAwait(false);

            return opened.Ok ? Command.Done : Result.Failure($"{project} did not open: {opened.Error}");
        }

        if (project.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
            return Result.Failure($"{project} did not open: {domain.Error}");

        Result<Project> read = Project.Read(files, json, project);
        if (!read.Ok)
            return Result.Failure($"The project {project} did not open: {read.Error}");

        process.Project = read.Value;

        return Command.Done;
    }
}
