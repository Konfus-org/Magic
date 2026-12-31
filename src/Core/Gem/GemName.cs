namespace Magic.Gem;

// The name of the gem that a type comes from, as the log names it.
internal static class GemName
{
    // The assembly of a gem, and of Core, has its name.
    public static string Get(Type type) => type.Assembly.GetName().Name ?? type.Name;
}
