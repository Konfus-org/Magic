using System.Collections.Immutable;

namespace Magic.Media;

/// <summary>
/// A part of a world that loads and unloads as one, such as a house, a level or the things that are always there: a
/// list of parts, each one entity.
/// </summary>
/// <remarks>
/// A position in its file starts at the place where the domain loads (<see cref="Worlds.World.LoadAsync"/>). A gem
/// reads its files, which have the form of a prefab file.
/// </remarks>
public sealed class Domain : IAsset<Domain>
{
    public required ImmutableArray<PrefabPart> Parts { get; init; }
}
