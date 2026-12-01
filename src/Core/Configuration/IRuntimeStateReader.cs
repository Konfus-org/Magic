using System.Text.Json.Nodes;

namespace Magic.Configuration;

/// <summary>
/// Reads the runtime state of the run's parts, as <c>query state</c> prints it, for a gem that saves it, such as a bug
/// report. Game thread.
/// </summary>
public interface IRuntimeStateReader
{
    /// <summary>
    /// Each property of each part with an <see cref="IRuntimeState"/>, by its path, as <c>Day.Hour</c>, with its value
    /// as JSON; null for a value that does not write as JSON.
    /// </summary>
    JsonObject ReadAll();
}
