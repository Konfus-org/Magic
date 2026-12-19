using Magic.Projects;

namespace Samples.ProjectName;

/// <summary>
/// The project's gem: the one class in its code that implements <see cref="IGem"/>.
/// </summary>
/// <remarks>
/// Magic makes it after the gems that the project lists, and calls the hooks that it implements every frame. Each
/// public property is a part that it makes, such as the settings that the console holds.
/// </remarks>
public sealed class EntryPoint : IGem { }
