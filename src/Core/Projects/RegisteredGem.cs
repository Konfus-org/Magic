using System.Reflection;

namespace Magic.Projects;

/// <summary>
/// A gem found and registered: what it is and what its registration gave, before it is made.
/// </summary>
/// <param name="Name">The gem's name, as the project lists it.</param>
/// <param name="Author">Who made it; its name when its project says nothing.</param>
/// <param name="Description">What it is, in a sentence; empty when its project says nothing.</param>
/// <param name="Version">Its version; 1.0.0 when its project says nothing.</param>
/// <param name="Assembly">Its code.</param>
/// <param name="Definition">What its registration gave.</param>
/// <param name="References">The listed gems its code references, which it loads after.</param>
/// <param name="Resources">The folder of its own assets; null when it has none.</param>
internal sealed record RegisteredGem(
    string Name,
    string Author,
    string Description,
    Version Version,
    Assembly Assembly,
    GemDefinition Definition,
    IReadOnlyList<string> References,
    string? Resources
);
