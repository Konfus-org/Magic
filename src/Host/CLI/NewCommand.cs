using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using Magic.Debugging;
using Magic.Utils;
using ParsedCommand = System.CommandLine.Command;

namespace Magic.CLI;

/// <summary>
/// <c>new</c>: makes a project or gem from the <c>dotnet new</c> templates of Magic, and passes on each option that
/// Magic does not know, such as <c>-o</c>.
/// </summary>
/// <remarks>
/// It is a command of the command line that Magic starts with. In a run, the CLI's <c>new asset</c> makes the file
/// of an asset.
/// </remarks>
internal static class NewCommand
{
    /// <summary>
    /// <c>new</c>, which runs <c>dotnet new</c> with <paramref name="runProcess"/>: it runs a program with its arguments
    /// until the program ends, and gives its exit code, or why it did not start.
    /// </summary>
    public static ParsedCommand CreateCommand(Func<string, IReadOnlyList<string>, Result<int>> runProcess, Log log)
    {
        Argument<string> template = new("template") { Description = "Which template: X in dotnet new magic-X" };
        Argument<string> name = new("name") { Description = "What to call it" };
        ParsedCommand make = new("new", "Makes a project or gem from Magic's dotnet new templates") { template, name };

        // Options Magic doesn't know, like -o or --force, go to dotnet new.
        make.TreatUnmatchedTokensAsErrors = false;
        make.SetAction(parsed =>
            CreateFromTemplate(
                parsed.GetRequiredValue(template),
                parsed.GetRequiredValue(name),
                parsed.UnmatchedTokens,
                runProcess,
                log
            )
        );

        return make;

        static void CreateFromTemplate(
            string template,
            string name,
            IReadOnlyList<string> options,
            Func<string, IReadOnlyList<string>, Result<int>> runProcess,
            Log log
        )
        {
            string fullTemplate = $"magic-{template}";

            // Holds the terminal until dotnet new ends: at launch nothing else runs yet.
            Result<int> exitCode = runProcess("dotnet", ["new", fullTemplate, "--name", name, .. options]);
            if (!exitCode.Ok)
                log.Error($"{name} was not made from {fullTemplate}: dotnet did not start: {exitCode.Error}");
            else if (exitCode.Value != 0)
                log.Error($"{name} was not made from {fullTemplate}: dotnet exited with code {exitCode.Value}.");
        }
    }

    /// <summary>
    /// Runs <paramref name="program"/> until it ends, and gives its exit code, or why it did not start.
    /// </summary>
    public static Result<int> RunProcess(string program, IReadOnlyList<string> arguments)
    {
        try
        {
            using Process process = Process.Start(program, arguments);
            process.WaitForExit();

            return Result.Success(process.ExitCode);
        }
        catch (Win32Exception ex)
        {
            return Result.Failure(ex.Message);
        }
    }
}
