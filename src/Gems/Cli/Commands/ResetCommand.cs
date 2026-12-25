using System.CommandLine;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>reset</c>: puts a setting of a gem, or each setting of a category, back at its default.
/// </summary>
/// <remarks>
/// A setting that restarts the run restarts it when its value changes. A setting of a part that its gem makes, such as
/// the window's title, has no default, and one that is read-only cannot change: for one key the command logs an
/// error, and for a category it leaves them out.
/// </remarks>
internal static class ResetCommand
{
    /// <summary>
    /// <c>reset</c>, which runs <see cref="Reset"/>.
    /// </summary>
    public static Command Create(Settings settings, JsonDialect json)
    {
        Argument<string> named = new("category-or-key")
        {
            Description = "A setting's key, as Rendering.Output.Palette, or a category, as Rendering.Output",
        };
        Command command = new("reset", "Puts a setting, or each setting of a category, back at its default") { named };
        command.SetAction(parsed => Reset(settings, json, parsed.GetRequiredValue(named)));

        return command;
    }

    private static void Reset(Settings settings, JsonDialect json, string named)
    {
        if (settings.Find(named) is { } one)
        {
            Result reset = one.Reset();
            if (reset.Ok)
                ProcessLog.One.Info($"Reset {one.Key} to {ValueText.Format(json, one.Value ?? "null")}.");
            else
                ProcessLog.One.Error($"{one.Key} was not reset: {reset.Error}");

            return;
        }

        // Taken first: a reset of a setting that restarts the run ends the gems, which empties the list.
        SettingProperty[] found = [.. settings.All.Where(property => SettingPaths.IsIn(property.Category, named))];
        if (found.Length == 0)
        {
            ProcessLog.One.Error(
                $"{named} was not reset: no gem has that setting or category; query settings lists them."
            );

            return;
        }

        int count = found.Count(property => property.Reset().Ok);
        ProcessLog.One.Info($"Reset {count} of the {found.Length} settings of {named}.");
    }
}
