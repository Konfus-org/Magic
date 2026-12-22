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
internal sealed class OpenCommand(App app, IFileSystem files, Assets assets, World world)
{
    /// <summary>
    /// <c>open</c>, which runs <see cref="OpenAsync"/>.
    /// </summary>
    internal Command Create(IProgress<LoadProgress> progress)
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
        command.SetAction((parsed, cancel) => OpenAsync(progress, parsed.GetRequiredValue(project)));

        return command;
    }

    /// <summary>
    /// Opens the domain that the running project has at the path or by the name, and returns the open, which
    /// <c>wait loaded</c> waits for. Else it reads the project at the path and has the app run it; one that won't read
    /// is logged as an error, and whatever runs goes on.
    /// </summary>
    private Task OpenAsync(IProgress<LoadProgress> progress, string project)
    {
        AssetHandle<Domain> domain = app.Project is null
            ? AssetHandle<Domain>.None
            : CommandLookups.FindAsset<Domain>(assets, project);
        if (domain != AssetHandle<Domain>.None)
            return OpenDomainAsync(project, domain, progress);

        if (project.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
        {
            Log.Error($"There is no domain at {project}.");

            return Task.CompletedTask;
        }

        Result<byte[]> bytes = files.ReadBytes(project);
        Result<Project> read = bytes.Ok ? Json.Read<Project>(bytes.Value) : Result.Failure(bytes.Error);
        if (!read.Ok)
        {
            Log.Error($"The project {project} did not open: {read.Error}");
            return Task.CompletedTask;
        }

        // The user's folder of a project has the project's name, and the user's caches are in the one named Cache.
        if (read.Value.Name.Equals("Cache", StringComparison.OrdinalIgnoreCase))
        {
            Log.Error($"The project {project} did not open: a project cannot have the name {read.Value.Name}.");
            return Task.CompletedTask;
        }

        app.Project = read.Value with { Path = project };

        return Task.CompletedTask;
    }

    private async Task OpenDomainAsync(string path, AssetHandle<Domain> domain, IProgress<LoadProgress> progress)
    {
        Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);
        if (!opened.Ok)
            Log.Error($"{path} did not open: {opened.Error}");
    }
}
