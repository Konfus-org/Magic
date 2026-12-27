namespace Magic.Gem;

/// <summary>
/// The name of the gem that a type comes from, as the log names it.
/// </summary>
internal static class GemName
{
    /// <summary>
    /// The name of the assembly of <paramref name="type"/>, which is the name of its gem, or of Core.
    /// </summary>
    public static string Get(Type type) => type.Assembly.GetName().Name ?? type.Name;
}
