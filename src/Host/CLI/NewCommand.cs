using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using Magic.Debugging;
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
    public static ParsedCommand CreateCommand(Log log)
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
                log
            )
        );

        return make;

        static void CreateFromTemplate(string template, string name, IReadOnlyList<string> options, Log log)
        {
            string fullTemplate = $"magic-{template}";
            try
            {
                using Process process = Process.Start("dotnet", ["new", fullTemplate, "--name", name, .. options]);

                // Holds the terminal until dotnet new ends: at launch nothing else runs yet.
                process.WaitForExit();
                if (process.ExitCode != 0)
                    log.Error($"{name} was not made from {fullTemplate}: dotnet exited with code {process.ExitCode}.");
            }
            catch (Win32Exception ex)
            {
                log.Error($"{name} was not made from {fullTemplate}: dotnet did not start: {ex.Message}");
            }
        }
    }
}
