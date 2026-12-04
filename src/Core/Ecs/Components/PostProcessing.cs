namespace Magic.Ecs.Components;

/// <summary>
/// The effects that change the picture, in the order that they run.
/// </summary>
/// <remarks>
/// Each effect is a material whose shader implements an effect contract of the shader library. A point effect
/// (<c>IPointEffect</c>) holds at each point of the world, so it shows from outside a volume. A pixel effect
/// (<c>IPixelEffect</c>) changes the picture, and a camera effect (<c>ICameraEffect</c>) sets values of a gem, such
/// as the bloom's: both fade in as the camera goes into a volume. Beside a
/// <see cref="Volume"/>, the effects hold inside the volume. With none, they hold everywhere, under every volume.
/// </remarks>
public record struct PostProcessing : IComponent
{
    public MaterialSlots Effects;
}
