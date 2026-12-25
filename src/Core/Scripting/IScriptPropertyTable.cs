using System.Text.Json;

namespace Magic.Scripting;

/// <summary>
/// The values of a copy of a script whose values are not C# properties, such as the fields of a Luau table.
/// </summary>
/// <remarks>
/// A copy without it has its values read and set through the JSON contract of its class. Game thread.
/// </remarks>
public interface IScriptPropertyTable
{
    /// <summary>
    /// Gives each value of the copy that a save keeps, by its name.
    /// </summary>
    IReadOnlyList<KeyValuePair<string, JsonElement>> Read();

    /// <summary>
    /// Sets each of <paramref name="values"/>, which a file or a save gives, on the copy.
    /// </summary>
    void Write(IReadOnlyList<KeyValuePair<string, JsonElement>> values);
}
