using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.Debugging;
using Magic.Gem;
using Magic.Utils;

namespace Magic.Development;

/// <summary>
/// Which gems a run starts and in what order: each after the gems that its code references.
/// </summary>
/// <remarks>
/// It finds and loads no code itself. A gem that cannot start is logged, and the others go on without it.
/// </remarks>
internal static class GemOrder
{
    /// <summary>
    /// The gems that <paramref name="listed"/> names, those that they need, and the code of the project, in the order
    /// that the run makes them.
    /// </summary>
    /// <param name="listed">The gems that the project lists, each a name or <c>name@version</c>.</param>
    /// <param name="project">The name of the project's code, or null when it has none.</param>
    /// <param name="add">Makes the code of a gem known, or of the project's code when the second value is true; or
    /// returns why there is none. Each listed name is added before any gem loads.</param>
    /// <param name="load">Loads the code that was added under a name. It adds each gem that the code needs and that was
    /// not added, and names it in <see cref="RegisteredGem.References"/>.</param>
    /// <param name="log">Gets why a gem is left out.</param>
    public static List<RegisteredGem> Resolve(
        ImmutableArray<string> listed,
        string? project,
        Func<string, bool, Result> add,
        Func<string, Result<RegisteredGem>> load,
        Log log
    )
    {
        List<(string Name, string Wanted)> named = [];
        HashSet<string> names = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string listing in listed)
        {
            // A listing is the gem's name, then optionally @ and the version it must have.
            int at = listing.IndexOf('@', StringComparison.Ordinal);
            string name = at < 0 ? listing : listing[..at];
            if (!names.Add(name))
            {
                log.Error($"Gem {name} is listed twice; it is started once.");

                continue;
            }

            Result added = add(name, false);
            if (added.Ok)
                named.Add((name, at < 0 ? string.Empty : listing[(at + 1)..]));
            else
                log.Error($"Gem {name} was not found: {added.Error}");
        }

        // The project's code comes after the listed gems, so a listed gem that it uses is made before it.
        if (project is not null)
        {
            if (!names.Add(project))
                log.Error($"The project's code is named {project}, as a gem that the project lists; it is not loaded.");
            else if (add(project, true) is { Ok: false } missing)
                log.Error($"The project's code was not found: {missing.Error}");
            else
                named.Add((project, string.Empty));
        }

        // A gem that a gem needs and the project does not list joins the end of the list, and the sort puts it before
        // the gems that need it.
        List<RegisteredGem> registered = [];
        for (int i = 0; i < named.Count; i++)
        {
            (string name, string wanted) = named[i];
            Result<RegisteredGem> loaded = load(name);
            if (!loaded.Ok)
            {
                log.Error(loaded.Error);

                continue;
            }

            RegisteredGem gem = loaded.Value;
            foreach (string need in gem.References)
            {
                if (!names.Add(need))
                    continue;

                log.Info($"Loading {need}, which {gem.Name} needs.");
                named.Add((need, string.Empty));
            }

            if (wanted.Length > 0 && !IsVersion(gem.Version, wanted))
            {
                log.Error($"Gem {name} is {gem.Version.ToString(3)}, but the project asks for {wanted}.");

                continue;
            }

            registered.Add(gem);
        }

        return Sort(registered, log);
    }

    // Each gem goes after the gems that its code references, and a gem in a cycle, or one that needs it, is left out.
    // The gems whose parts a gem takes need no order here, because they are made before it when it is made.
    private static List<RegisteredGem> Sort(List<RegisteredGem> registered, Log log)
    {
        Dictionary<string, RegisteredGem> byName = registered.ToDictionary(
            gem => gem.Name,
            StringComparer.OrdinalIgnoreCase
        );
        List<RegisteredGem> sorted = [];
        HashSet<RegisteredGem> placed = [];
        HashSet<RegisteredGem> refused = [];
        HashSet<RegisteredGem> visiting = [];
        foreach (RegisteredGem gem in registered)
        {
            Place(gem);
        }

        return sorted;

        bool Place(RegisteredGem gem)
        {
            if (placed.Contains(gem))
                return true;

            // A gem visited again before it is placed is in a cycle; the gem that needs it says so.
            if (refused.Contains(gem) || !visiting.Add(gem))
                return false;

            foreach (string name in gem.References)
            {
                RegisteredGem? need = byName.GetValueOrDefault(name);
                if (need == gem || (need is not null && Place(need)))
                    continue;

                string why =
                    need is not null && visiting.Contains(need) ? "which needs it: a cycle" : "which was not started";
                log.Error($"Gem {gem.Name} was not started: it needs {name}, {why}.");
                visiting.Remove(gem);
                refused.Add(gem);

                return false;
            }

            visiting.Remove(gem);
            placed.Add(gem);
            sorted.Add(gem);

            return true;
        }
    }

    // The version must match each part that the wanted text gives, as 1, 1.2 or 1.2.3.
    private static bool IsVersion(Version version, string wanted)
    {
        ReadOnlySpan<int> parts = [version.Major, version.Minor, version.Build, version.Revision];
        string[] asked = wanted.Split('.');
        if (asked.Length > parts.Length)
            return false;

        for (int i = 0; i < asked.Length; i++)
        {
            bool isNumber = int.TryParse(asked[i], NumberStyles.None, CultureInfo.InvariantCulture, out int part);
            if (!isNumber || part != parts[i])
                return false;
        }

        return true;
    }
}
