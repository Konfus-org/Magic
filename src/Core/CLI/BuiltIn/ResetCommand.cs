using System.Linq;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Setting;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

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
    public static Command CreateCommand(Settings settings, JsonDialect json, Log log)
    {
        Parameter<string> named = new(
            "category-or-key",
            "A setting's key, as Rendering.Output.Palette, or a category, as Rendering.Output"
        );

        return new Command(
            "reset",
            "Puts a setting, or each setting of a category, back at its default",
            arguments => Reset(settings, json, arguments.Get(named), log)
        )
        {
            Parameters = [named],
        };
    }

    private static Result<JsonObject?> Reset(Settings settings, JsonDialect json, string named, Log log)
    {
        if (settings.Find(named) is { Ok: true } setting)
        {
            SettingProperty one = setting.Value;
            Result reset = one.Reset();
            if (!reset.Ok)
                return Result.Failure($"{one.Key} was not reset: {reset.Error}");

            log.Info($"Reset {one.Key} to {ValueText.Format(json, one.Value ?? "null")}.");

            return Command.Done;
        }

        // Taken first: a reset of a setting that restarts the run ends the gems, which empties the list.
        SettingProperty[] found = [.. settings.All.Where(property => SettingPaths.IsIn(property.Category, named))];
        if (found.Length == 0)
        {
            return Result.Failure(
                $"{named} was not reset: no gem that the project lists has that setting or category; query settings lists them."
            );
        }

        int count = found.Count(property => property.Reset().Ok);
        log.Info($"Reset {count} of the {found.Length} settings of {named}.");

        return Command.Done;
    }
}
