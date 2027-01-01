using Magic.Ecs;
using Magic.Media;

namespace Magic.Landscape.Resources.Components;

/// <summary>
/// The terrain that an entity draws: the section of <see cref="Source"/> whose corner is the entity's position, a
/// column of all heights that is <see cref="Size"/> metres along x and z, which the <see cref="SectionLoader"/> gives
/// the entity's renderer.
/// </summary>
/// <remarks>
/// The entity has a transform and a renderer that holds the materials and no model. Its x and z are multiples of
/// <see cref="Size"/>, so the sections do not overlap. The source's <c>.meta</c> has the tag <c>terrain</c>, and its
/// frame is the world's.
/// </remarks>
public record struct Terrain : IComponent
{
    public AssetHandle<Model> Source;

    /// <summary>
    /// The metres that a section spans along x and along z, above 0.
    /// </summary>
    public float Size;
}
