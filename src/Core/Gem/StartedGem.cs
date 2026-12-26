using System.Collections.Immutable;

namespace Magic.Gem;

/// <summary>
/// A gem that the run started, with the names of the types that it provides.
/// </summary>
public sealed record StartedGem(string Name, Version Version, string Author, ImmutableArray<string> Provides);
