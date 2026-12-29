using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.SaveFiles;

/// <summary>
/// The CLI commands <c>save &lt;name&gt;</c> and <c>load &lt;name&gt;</c>.
/// </summary>
/// <remarks>
/// A save is <c>Magic/&lt;project&gt;/Saves/&lt;name&gt;.save</c> under the local application data of the user. Each
/// command has <c>wait loaded</c> wait for its work on the world. The snapshot of a save is taken when its command
/// runs. The CLI runs one command at a time and <c>save</c> ends when its file is written, so <c>save a</c> then
/// <c>load a</c> in two lines loads what the first saved.
/// </remarks>
internal static class SaveCommands
{
    /// <summary>
    /// <c>save</c>, which runs <see cref="SaveAsync"/>.
    /// </summary>
    internal static Command CreateSaveCommand(Project project, World world, IFileSystem files, Folders folders, Log log)
    {
        Parameter<string> name = new("name", "The save's name");

        return new Command(
            "save",
            "Saves the game as Magic/<project>/Saves/<name>.save in the user's local application data",
            (arguments, _) => SaveAsync(project, world, files, folders, arguments.Get(name), log)
        )
        {
            Parameters = [name],
        };
    }

    /// <summary>
    /// <c>load</c>, which runs <see cref="LoadAsync"/>.
    /// </summary>
    internal static Command CreateLoadCommand(
        Project project,
        World world,
        IFileSystem files,
        Folders folders,
        IProgress<LoadProgress> progress
    )
    {
        Parameter<string> name = new("name", "The save's name");

        return new Command(
            "load",
            "Puts the game back as the save named <name> holds it",
            (arguments, _) => LoadAsync(project, world, files, folders, progress, arguments.Get(name))
        )
        {
            Parameters = [name],
        };
    }

    private static async Task<Result<JsonObject?>> SaveAsync(
        Project project,
        World world,
        IFileSystem files,
        Folders folders,
        string name,
        Log log
    )
    {
        string path = GetPath(folders, project, name);
        Result<byte[]> bytes = await world.SerializeAsync(CancellationToken.None).ConfigureAwait(false);
        Result saved = bytes.Ok
            ? await files.WriteBytesAsync(path, bytes.Value, CancellationToken.None).ConfigureAwait(false)
            : Result.Failure(bytes.Error);
        if (!saved.Ok)
            return Result.Failure($"The game was not saved as {name}: {saved.Error}");

        log.Info($"Saved the game as {name}.");

        return Command.Done;
    }

    private static async Task<Result<JsonObject?>> LoadAsync(
        Project project,
        World world,
        IFileSystem files,
        Folders folders,
        IProgress<LoadProgress> progress,
        string name
    )
    {
        Result<byte[]> bytes = await files
            .ReadBytesAsync(GetPath(folders, project, name), CancellationToken.None)
            .ConfigureAwait(false);
        Result loaded = bytes.Ok
            ? await world.DeserializeAsync(bytes.Value, progress, CancellationToken.None).ConfigureAwait(false)
            : Result.Failure(bytes.Error);

        return loaded.Ok ? Command.Done : Result.Failure($"The save {name} was not loaded: {loaded.Error}");
    }

    private static string GetPath(Folders folders, Project project, string name) =>
        folders.RelativeToUser(project.Name, "Saves", name + ".save");
}
