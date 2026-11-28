using System.Diagnostics.CodeAnalysis;

namespace Magic.Configuration;

/// <summary>
/// The state of a part of a gem that the console reads and writes while the game runs, as <c>query Window.Title</c>
/// and <c>set Window.Title "my run"</c>.
/// </summary>
/// <remarks>
/// <para>
/// Put the marker on the class of a part, or on an interface that the part provides, with a
/// <see cref="System.ComponentModel.CategoryAttribute"/>: the category is the first word of each path. The console
/// shows the public properties of the type that has the category, and writes those that have a public setter. A
/// <see cref="System.ComponentModel.DisplayNameAttribute"/> gives a property another name, and
/// <c>[Browsable(false)]</c> hides it. Write each doc comment in plain text, as for <see cref="ISettings"/>.
/// </para>
/// <para>
/// The state is not saved, as settings are. When the run restarts, as after a build of the code of the run, each
/// property that the console can set gets back the value that the run left. It gets it after the gem's constructor, so
/// read it in a hook, not in the constructor.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1040:Avoid empty interfaces",
    Justification = "A marker: what gives a part's properties to the console, as ISettings does for settings."
)]
public interface IRuntimeState;
