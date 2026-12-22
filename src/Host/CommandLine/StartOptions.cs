using System.CommandLine;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CommandLine;

/// <summary>
/// The command line that Magic starts with: <c>open</c> and a project, or <c>new</c> and a template, and the options
/// that set how the app runs.
/// </summary>
/// <remarks>
/// The console gem runs the lines that come after it. Only <c>open</c> runs a project: each other command does its job,
/// and then Magic exits.
/// </remarks>
internal static class StartOptions
{
    /// <summary>
    /// Applies <paramref name="commandLine"/> to <paramref name="app"/>, or returns why it does not apply.
    /// </summary>
    public static Result Apply(string[] commandLine, App app, DebugSettings debug, Settings settings, IFileSystem files)
    {
        Argument<string> path = new("project") { Description = "The .magic file to run" };
        Command open = new("open", "Opens the project at the given path and runs it") { path };
        open.SetAction(parsed => OpenProject(app, files, parsed.GetRequiredValue(path)));

        RootCommand root = new("Magic CLI.\nAllows interaction with the Magic game engine from the command line.")
        {
            Subcommands = { open, NewCommand.Create() },
        };
        foreach (Option option in AppOptions.Create(app, debug))
        {
            root.Options.Add(option);
        }

        root.Options.Add(
            AppOptions.Create<string>(
                "--owner",
                "Run for an app that holds the standard input and output, as --owner Wizard",
                name => app.Owner = new AppOwner(name)
            )
        );
        root.Options.Add(
            AppOptions.Create<string[]>(
                "--configure",
                "Set settings as their gems are made, as --configure Window.Mode=windowed Rendering.Resolution=\"1280 720\"",
                pairs => Configure(settings, pairs)
            )
        );

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        root.SetAction(_ => { });
        ParseResult parsed = root.Parse(commandLine);
        if (parsed.Errors.Count > 0)
            return Result.Failure(string.Join("; ", parsed.Errors.Select(error => error.Message)));

        if (parsed.Action == root.Action)
            return Result.Failure(
                "it has no command; open a project with 'Magic open <project>', or see 'Magic --help'."
            );

        _ = parsed.Invoke();

        return Result.Success();
    }

    private static void OpenProject(App app, IFileSystem files, string path)
    {
        Result<Project> read = Project.Read(files, path);
        if (read.Ok)
            app.Project = read.Value;
        else
            Log.Error($"The project {path} did not open: {read.Error}");
    }

    private static void Configure(Settings settings, string[] pairs)
    {
        foreach (string pair in pairs)
        {
            string[] keyAndValue = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (keyAndValue.Length == 2)
                settings.Configure(keyAndValue[0], keyAndValue[1]);
            else
                Log.Error($"--configure {pair} was not set: it is no Key=value.");
        }
    }
}
