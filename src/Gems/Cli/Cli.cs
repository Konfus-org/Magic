using System.CommandLine;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;
using GemServices = Magic.Projects.Services;
using RuntimeCommands = Magic.CommandLine.Services.Commands;

namespace Magic.CommandLine;

/// <summary>
/// The CLI: the commands that a person types or pipes in, run against the <see cref="App"/>.
/// </summary>
/// <remarks>
/// The host reads the command line that Magic starts with. The CLI runs the lines that come after it, and holds
/// them until the world has started.
/// </remarks>
public sealed class Cli
{
    private readonly ITerminal _terminal;

    private readonly RuntimeCommands _commands;

    internal Cli(GemServices services)
    {
        _terminal = services.Get<ITerminal>();
        IFileSystem files = services.Get<IFileSystem>();
        World world = services.Get<World>();
        Option<string> output = QueryCommand.CreateOutput();
        Command query = QueryCommand.Create(services.Get<Settings>(), files, world, output, _terminal);

        // The root holds the commands that others go under. A typed line can give an option of the root, as help,
        // without its leading --.
        RootCommand root = new("The Magic CLI.") { Subcommands = { query } };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        root.SetAction(_ => { });
        _commands = new RuntimeCommands(root, query, output, files, _terminal);

        // The commands of each gem, this one too, as they come.
        services.Get<CliCommands>().Take(_commands.Add);

        // No typed line runs until the world has started.
        _commands.Run(_ => world.Started);
    }

    /// <summary>
    /// Runs the next typed line when the current command has ended.
    /// </summary>
    public void Update(in Frame frame)
    {
        // The path of each screenshot that the renderer saved is a result.
        foreach (ScreenshotSaved saved in frame.Events.Get<ScreenshotSaved>())
        {
            _terminal.WriteResult(saved.Path);
        }

        if (_commands.IsRunning)
            return;

        if (_terminal.Lines.TryRead(out string? line))
        {
            Result ran = _commands.Execute(line);
            if (!ran.Ok)
                Log.Error($"Couldn't run '{line}': {ran.Error}");
        }
    }
}
