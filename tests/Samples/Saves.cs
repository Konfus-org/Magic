using System.Text.Json;
using Magic.Files;
using Magic.Scripting;
using Magic.Utils;

namespace Magic.Samples.Tests;

/// <summary>
/// The values of a script as a save holds them.
/// </summary>
internal static class Saves
{
    /// <summary>
    /// A new copy of <paramref name="script"/> with the values that a save keeps of it.
    /// </summary>
    public static T Copy<T>(JsonDialect json, T script)
        where T : class, IScript
    {
        Result<object> read = json.Read(Write(json, script), typeof(T));

        return read.Value as T ?? throw new InvalidOperationException($"The script was not read: {read.Error}");
    }

    /// <summary>
    /// The values that a save keeps of <paramref name="script"/>, as JSON.
    /// </summary>
    public static JsonElement Write<T>(JsonDialect json, T script)
        where T : class, IScript
    {
        Result<JsonElement> written = json.Write(script, typeof(T));

        return written.Ok
            ? written.Value
            : throw new InvalidOperationException($"The script was not written: {written.Error}");
    }
}
