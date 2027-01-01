using Magic.Ecs;
using Magic.Media;

namespace Magic.Resources.Components;

/// <summary>
/// Light from a rectangle, like a window or a panel, that faces along the +Z of its entity.
/// </summary>
/// <remarks>
/// <see cref="Width"/> and <see cref="Height"/> give its size in metres along the X and the Y of its entity, before
/// the scale of the entity. <see cref="Intensity"/>, in candela as from its center, scales <see cref="Color"/>: each
/// part of the rectangle gives the same light to all of its front, so its luminance in nits is its intensity over
/// its area. It lights nothing behind it, and nothing past its reach. It has no texture. Its shadow comes from the
/// center of the rectangle, as a point light's does, and is as soft as the shadow of a disc with the area of the
/// rectangle.
/// </remarks>
public record struct RectLight : IComponent
{
    public Color Color = new(1, 1, 1);

    public float Intensity = 255;

    public float Width = 1;

    public float Height = 1;

    /// <summary>
    /// Metres it reaches; 0 for as far as its intensity is seen.
    /// </summary>
    public float Range;

    /// <summary>
    /// Whether it casts no shadow, so that its light goes through everything at almost no cost to draw.
    /// </summary>
    // Negative, because a new one casts shadows and the default of a struct is false.
    public bool IsShadowless;

    public RectLight() { }

    public readonly float Reach => Range == 0 ? SpotLight.GetReach(Intensity) : Range;
}
