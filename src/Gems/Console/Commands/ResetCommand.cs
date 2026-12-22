using System.CommandLine;
using System.Linq;
using Magic.Debugging;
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
internal sealed class ResetCommand(Settings settings)
{
    /// <summary>
    /// <c>reset</c>, which runs <see cref="Reset"/>.
    /// </summary>
    internal Command Create()
    {
        Argument<string> named = new("category-or-key")
        {
            Description = "A setting's key, as Rendering.Output.Palette, or a category, as Rendering.Output",
        };
        Command command = new("reset", "Puts a setting, or each setting of a category, back at its default") { named };
        command.SetAction(parsed => Reset(parsed.GetRequiredValue(named)));

        return command;
    }

    private void Reset(string named)
    {
        if (settings.Find(named) is { } one)
        {
            Result reset = settings.Reset(one);
            if (reset.Ok)
                Log.Info($"Reset {one.Key} to {ValueText.Format(one.Value ?? "null")}.");
            else
                Log.Error($"{one.Key} was not reset: {reset.Error}");

            return;
        }

        // Taken first: a reset of a setting that restarts the run ends the gems, which empties the list.
        SettingProperty[] found = [.. settings.All.Where(property => SettingPaths.IsIn(property.Category, named))];
        if (found.Length == 0)
        {
            Log.Error($"{named} was not reset: no gem has that setting or category; query settings lists them.");

            return;
        }

        int count = found.Count(property => settings.Reset(property).Ok);
        Log.Info($"Reset {count} of the {found.Length} settings of {named}.");
    }
}
