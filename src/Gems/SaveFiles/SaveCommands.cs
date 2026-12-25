using System.CommandLine;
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
    internal static Command CreateSaveCommand(Project project, World world, IFileSystem files, Log log)
    {
        Argument<string> name = new("name") { Description = "The save's name" };
        Command command = new(
            "save",
            "Saves the game as Magic/<project>/Saves/<name>.save in the user's local application data"
        )
        {
            name,
        };
        command.SetAction((parsed, cancel) => SaveAsync(project, world, files, parsed.GetRequiredValue(name), log));

        return command;
    }

    /// <summary>
    /// <c>load</c>, which runs <see cref="LoadAsync"/>.
    /// </summary>
    internal static Command CreateLoadCommand(
        Project project,
        World world,
        IFileSystem files,
        IProgress<LoadProgress> progress,
        Log log
    )
    {
        Argument<string> name = new("name") { Description = "The save's name" };
        Command command = new("load", "Puts the game back as the save named <name> holds it") { name };
        command.SetAction(
            (parsed, cancel) => LoadAsync(project, world, files, progress, parsed.GetRequiredValue(name), log)
        );

        return command;
    }

    private static async Task SaveAsync(Project project, World world, IFileSystem files, string name, Log log)
    {
        string path = GetPath(project, name);
        Result<byte[]> bytes = await world.SaveAsync(CancellationToken.None).ConfigureAwait(false);
        Result saved = bytes.Ok
            ? await files.WriteAsync(path, bytes.Value, CancellationToken.None).ConfigureAwait(false)
            : Result.Failure(bytes.Error);
        if (saved.Ok)
            log.Info($"Saved the game as {name}.");
        else
            log.Error($"The game was not saved as {name}: {saved.Error}");
    }

    private static async Task LoadAsync(
        Project project,
        World world,
        IFileSystem files,
        IProgress<LoadProgress> progress,
        string name,
        Log log
    )
    {
        Result<byte[]> bytes = await files
            .ReadBytesAsync(GetPath(project, name), CancellationToken.None)
            .ConfigureAwait(false);
        Result loaded = bytes.Ok
            ? await world.RestoreAsync(bytes.Value, progress, CancellationToken.None).ConfigureAwait(false)
            : Result.Failure(bytes.Error);
        if (!loaded.Ok)
            log.Error($"The save {name} was not loaded: {loaded.Error}");
    }

    private static string GetPath(Project project, string name) =>
        Folders.RelativeToUser(project.Name, "Saves", name + ".save");
}
