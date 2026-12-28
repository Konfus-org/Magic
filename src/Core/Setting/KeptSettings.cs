using System.Text.Json;

namespace Magic.Setting;

/// <summary>
/// What the settings keep from one run to the next: the overrides of each project, and the values of
/// <c>--configure</c> that no gem took yet.
/// </summary>
/// <remarks>
/// The host makes it one time. Each run makes its <see cref="Settings"/> over it, so a gem that is made again after a
/// restart runs with the values that it ran with.
/// </remarks>
/// <param name="canRestart">Whether a new value of a setting that requires a restart restarts the run.</param>
internal sealed class KeptSettings(bool canRestart)
{
    public bool CanRestart => canRestart;

    // The overrides by key, in a table for each project, by its name.
    public Dictionary<string, Dictionary<string, JsonElement>> Overrides { get; } = [];

    // Each value of --configure given before a project opened, until a gem with the key is made.
    public Dictionary<string, string> GivenAtLaunch { get; } = [with(StringComparer.OrdinalIgnoreCase)];

    // The keys that are not saved: the table keeps them, but the file does not.
    public HashSet<string> NotSaved { get; } = [with(StringComparer.OrdinalIgnoreCase)];

    // The command line gives its values before a project opens, when no gem runs: each waits for the gem with its key.
    public void Configure(string key, string text) => GivenAtLaunch[key] = text;
}
