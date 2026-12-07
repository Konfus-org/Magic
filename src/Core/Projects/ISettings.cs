using System.Diagnostics.CodeAnalysis;

namespace Magic.Projects;

/// <summary>
/// The settings of a gem: a <c>sealed class</c> of settable properties with a
/// <see cref="System.ComponentModel.CategoryAttribute"/>, each with its default and a doc comment. Or a part that the
/// gem makes, such as the window, whose properties the console reads and sets.
/// </summary>
/// <remarks>
/// <para>
/// Write each doc comment in plain text, because <see cref="SettingsManager"/> lists the property with it. A property can
/// have a category of its own, and a <see cref="RequireRestartAttribute"/> when the gem reads it only when the gem is
/// made.
/// </para>
/// <para>
/// The <c>EntryPoint</c> of the gem takes the settings in its constructor, with the defaults and the changes from
/// earlier runs. It exports them as a public property, and gives them to the parts that read them.
/// </para>
/// <para>
/// A part that the gem makes itself, a class with no public constructor that takes nothing or an interface of the
/// part, is only listed: the category can be on the interface. Its properties with no public setter are read-only.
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
