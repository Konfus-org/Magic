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
    public static Command Create(
        App app,
        IFileSystem files,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress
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
            (parsed, cancel) => OpenAsync(app, files, assets, world, progress, parsed.GetRequiredValue(project))
        );

        return command;
    }

    // Opens the domain that the running project has at the path or by the name, and returns the open, which
    // wait loaded waits for. Else it reads the project at the path and has the app run it; one that won't read
    // is logged as an error, and whatever runs goes on.
    private static Task OpenAsync(
        App app,
        IFileSystem files,
        Assets assets,
        World world,
        IProgress<LoadProgress> progress,
        string project
    )
    {
        AssetHandle<Domain> domain = CommandLookups.FindAsset<Domain>(assets, project);
        if (domain != AssetHandle<Domain>.None)
            return OpenDomainAsync(world, progress, project, domain);

        if (project.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
        {
            Log.Error($"There is no domain at {project}.");

            return Task.CompletedTask;
        }

        Result<Project> read = Project.Read(files, project);
        if (!read.Ok)
        {
            Log.Error($"The project {project} did not open: {read.Error}");
            return Task.CompletedTask;
        }

        app.Project = read.Value;

        return Task.CompletedTask;
    }

    private static async Task OpenDomainAsync(
        World world,
        IProgress<LoadProgress> progress,
        string path,
        AssetHandle<Domain> domain
    )
    {
        Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);
        if (!opened.Ok)
            Log.Error($"{path} did not open: {opened.Error}");
    }
}
