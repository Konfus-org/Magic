using System.CommandLine;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>open</c>: runs the project at a path and ends the run of any other, or opens a domain of the running project,
/// by its path or its name, in place of the world.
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
        App app,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress,
        Log log
    )
    {
        Argument<string> project = new("project")
        {
            Description = "The .magic file to run; or the path or the name of a domain of the running project",
        };
        Command command = new(
            "open",
            "Opens the project at the given path and runs it, ending the run of any other; or opens a domain of the running project in place of the world"
        )
        {
            project,
        };
        command.SetAction(
            (parsed, cancel) =>
                OpenAsync(app, files, json, assets, world, progress, parsed.GetRequiredValue(project), log)
        );

        return command;
    }

    // The task ends when a domain is open, which wait loaded waits for. A project that won't read is logged as an
    // error, and whatever runs goes on.
    private static async Task OpenAsync(
        App app,
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress,
        string project,
        Log log
    )
    {
        AssetHandle<Domain> domain = CommandLookups.FindAsset<Domain>(assets, project);
        if (domain != AssetHandle<Domain>.None)
        {
            Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);
            if (!opened.Ok)
                log.Error($"{project} did not open: {opened.Error}");

            return;
        }

        if (project.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
        {
            log.Error($"There is no domain at {project}.");

            return;
        }

        Result<Project> read = Project.Read(files, json, project);
        if (!read.Ok)
        {
            log.Error($"The project {project} did not open: {read.Error}");

            return;
        }

        app.Project = read.Value;
    }
}
