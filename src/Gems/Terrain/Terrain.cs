using Magic.Ecs;
using Magic.Media;

namespace Magic.Terrain;

/// <summary>
/// The terrain that an entity draws: the section of <see cref="Source"/> whose corner is the entity's chunk's, a column
/// of all heights that spans <see cref="Chunks"/> chunks along x and z, or its coarse model when it is far, which the
/// <see cref="SectionLoader"/> gives the entity's renderer by its distance from the cameras.
/// </summary>
/// <remarks>
/// The entity is in the <c>.chunk</c> file of that chunk, at the chunk's corner, with a renderer that holds the
/// materials and no model. The chunk is at height 0, and its x and z are multiples of <see cref="Chunks"/>, so the
/// sections do not overlap. The source's <c>.meta</c> has the tag <c>terrain</c>, and <c>coarse</c> for the coarse
/// models, and its frame is the domain's.
/// </remarks>
public record struct Terrain : IComponent
{
    public Handle<Model> Source;

    /// <summary>
    /// The chunks that a section spans along x and along z, 1 or more.
    /// </summary>
    public int Chunks;
}
