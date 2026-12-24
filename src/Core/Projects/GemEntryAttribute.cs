namespace Magic.Projects;

/// <summary>
/// The entry of a gem's assembly, which the build writes: it calls the gem's <c>Registration.Register</c>, and names
/// the folder of the gem's own assets and the gems that the gem needs.
/// </summary>
/// <remarks>
/// The development host loads a gem's assembly by its path and reads this attribute. A published program calls each
/// registration directly. A gem never writes it: the build writes it from the gem's root namespace and from the gems
/// that its project references.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public abstract class GemEntryAttribute(string resources, params string[] needs) : Attribute
{
    /// <summary>
    /// The source folder of the gem's own assets, which a build that is not a release records, so an edit reaches a
    /// running engine without a build; null in a release, which copies them beside the gem.
    /// </summary>
    public string? Resources { get; } = resources.Length > 0 ? resources : null;

    /// <summary>
    /// The gems that this gem needs, which load with it when the project does not list them.
    /// </summary>
    public IReadOnlyList<string> Needs { get; } = needs;

    /// <summary>
    /// Calls the gem's <c>Registration.Register</c>.
    /// </summary>
    public abstract void Register(GemDescription gem);
}
