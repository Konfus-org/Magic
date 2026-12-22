namespace Magic.Projects;

/// <summary>
/// The entry of a gem's assembly, which the build writes: it calls the gem's <c>Gem.Register</c> and names the gems
/// that the gem needs.
/// </summary>
/// <remarks>
/// The development host loads a gem's assembly by its path and reads this attribute. A published program calls each
/// registration directly. A gem never writes it: the build writes it from the gem's root namespace and from the gems
/// that its project references.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public abstract class GemEntryAttribute(params string[] needs) : Attribute
{
    /// <summary>
    /// The gems that this gem needs, which load with it when the project does not list them.
    /// </summary>
    public IReadOnlyList<string> Needs { get; } = needs;

    /// <summary>
    /// Calls the gem's <c>Gem.Register</c>.
    /// </summary>
    public abstract void Register(GemBuilder gem);
}
