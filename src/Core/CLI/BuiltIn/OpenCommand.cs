using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>open</c>: runs a project, or opens a domain of the running project.
/// </summary>
internal static class OpenCommand
{
    public static Command CreateCommand(App app, IFileSystem files, JsonFormat coreJson)
    {
        Parameter<string> project = new(
            "project",
            "The .magic file to run; or the path, the id or the name of a domain of the running project"
        );

        return new Command(
            "open",
            "Opens the project at the given path and runs it, ending the run of any other; or opens a domain of the running project in place of the world",
            (arguments, cancel) => OpenAsync(app, files, coreJson, arguments.Get(project), cancel)
        )
        {
            Parameters = [project],
        };
    }

    // The task ends when a domain is open, which wait loaded waits for. A project that does not read is an error, and
    // whatever runs goes on.
    private static async Task<Result<JsonObject?>> OpenAsync(
        App app,
        IFileSystem files,
        JsonFormat coreJson,
        string path,
        CancellationToken cancel
    )
    {
        // Only a run has a world and its domains.
        if (app.Services.Find<World>() is { } world)
        {
            Result<AssetHandle<Domain>> domain = CommandLookups.FindAsset<Domain>(app.Services.Get<Assets>(), path);
            if (domain.Ok)
            {
                Result<LoadedDomain> opened = await world
                    .OpenAsync(domain.Value, app.Services.Get<ITerminal>().Progress, cancel)
                    .ConfigureAwait(false);

                return opened.Ok ? Command.Done : Result.Failure($"{path} did not open: {opened.Error}");
            }

            if (path.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
                return Result.Failure($"{path} did not open: {domain.Error}");
        }

        Result<Project> read = Project.Read(files, coreJson, path);
        if (!read.Ok)
            return Result.Failure($"The project {path} did not open: {read.Error}");

        app.Project = read.Value;

        return Command.Done;
    }
}
