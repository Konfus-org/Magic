using System.Diagnostics.CodeAnalysis;

namespace Magic.Projects;

/// <summary>
/// The settings of a gem: a <c>sealed class</c> of settable properties, each with its default and a doc comment. Or a
/// part that the gem makes, such as the window, whose properties the console reads and sets.
/// </summary>
/// <remarks>
/// <para>
/// Settings that the store makes implement <see cref="ISettings{TSelf}"/>, whose <see cref="ISettings{TSelf}.Keys"/>
/// say the category of their keys, the properties that require a restart and those that are not saved. The gem names
/// the type's JSON contract in its <c>Register</c>, as <c>gem.Settings(GemJson.Default.GemSettings)</c>, and the store
/// reads the properties from it.
/// </para>
/// <para>
/// The <c>Create</c> of the gem takes the settings from the services, with the defaults and the changes from earlier
/// runs, and gives them to the parts that read them.
/// </para>
/// <para>
/// A part that the gem makes itself and names with <c>Settings(get, contract, keys)</c>, such as the window, is only
/// listed: the gem names the interface whose properties the console reaches. Its properties with no public setter are read-only.
/// None of its values is saved. When the run restarts, the part gets the values that the last run left, after the
/// constructor of its gem, so read them in a hook.
/// </para>
/// <para>
/// A change is written on this same object, one property at a time, on the game thread. The render thread can read one
/// old value and one new value.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1040:Avoid empty interfaces",
    Justification = "A marker: what makes a part a gem's settings, which Core lists, and makes when it can."
)]
public interface ISettings;

/// <summary>
/// Settings that the store makes, with the keys that their type gives.
/// </summary>
/// <remarks>
/// The keys are on the type, so that each registration of the type has the same keys.
/// </remarks>
public interface ISettings<TSelf> : ISettings
    where TSelf : class, ISettings<TSelf>
{
    /// <summary>
    /// The category of the keys, the properties that require a restart and the properties that are not saved.
    /// </summary>
    static abstract SettingsKeys Keys { get; }
}
