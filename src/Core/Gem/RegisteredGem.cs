namespace Magic.Gem;

// A gem found and registered: what it is and what its registration gave, before it is made.
//
// Its name is as the project lists it. When its project says nothing, its author is its name, its description is
// empty and its version is 1.0.0. It loads after the listed gems that its code references. The folder of its own
// assets is null when it has none.
internal sealed record RegisteredGem(
    string Name,
    string Author,
    string Description,
    Version Version,
    GemDescription Given,
    IReadOnlyList<string> References,
    string? Resources
);
