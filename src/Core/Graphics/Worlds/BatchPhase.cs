namespace Magic.Graphics.Worlds;

/// <summary>
/// Where in the frame a batch draws: Bevy's <c>RenderPhaseType</c>, from its material's alpha mode and transmission.
/// The <c>BATCH_PHASE_*</c> of <c>World/World.slang</c> are its twins.
/// </summary>
public enum BatchPhase : byte
{
    Opaque,

    /// <summary>
    /// Opaque, with what is under the material's alpha cutoff cut out.
    /// </summary>
    Masked,

    /// <summary>
    /// Light goes through it: it draws over the opaque picture and refracts it, the far surface of a pixel first.
    /// </summary>
    Transmissive,

    /// <summary>
    /// It blends over what is behind it, the far surface of a pixel first.
    /// </summary>
    Transparent,
}
