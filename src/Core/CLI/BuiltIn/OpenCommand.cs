using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>open</c>: runs a project, or opens a realm of the running project.
/// </summary>
internal static class OpenCommand
{
    public static Command CreateCommand(App app, IFileSystem files, JsonFormat coreJson)
    {
        Parameter<string> project = new(
            "project",
            "The .magic file to run; or the path, the id or the name of a realm of the running project"
        );

        return new Command(
            "open",
            "Opens the project at the given path and runs it, ending the run of any other; or opens a realm of the running project in place of the open one",
            (arguments, cancel) => OpenAsync(app, files, coreJson, arguments.Get(project), cancel)
        )
        {
            Parameters = [project],
        };
    }

    // The task ends when a realm is open, which wait loaded waits for. A project that does not read is an error, and
    // whatever runs goes on.
    private static async Task<Result<JsonObject?>> OpenAsync(
        App app,
        IFileSystem files,
        JsonFormat coreJson,
        string path,
        CancellationToken cancel
    )
    {
        // Only a run has a world and its realms.
        if (app.Services.Find<World>() is { } world)
        {
            Result<AssetHandle<Realm>> realm = CommandLookups.FindAsset<Realm>(app.Services.Get<Assets>(), path);
            if (realm.Ok)
            {
                Result opened = await world
                    .OpenAsync(realm.Value, app.Services.Get<ITerminal>().Progress, cancel)
                    .ConfigureAwait(false);

                return opened.Ok ? Command.Done : Result.Failure($"{path} did not open: {opened.Error}");
            }

            if (path.EndsWith(".realm", StringComparison.OrdinalIgnoreCase))
                return Result.Failure($"{path} did not open: {realm.Error}");
        }

        Result<Project> read = Project.Read(files, coreJson, path);
        if (!read.Ok)
            return Result.Failure($"The project {path} did not open: {read.Error}");

        app.Project = read.Value;

        return Command.Done;
    }
}
