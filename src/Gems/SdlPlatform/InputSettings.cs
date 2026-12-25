namespace Magic.SdlPlatform;

/// <summary>
/// How the mouse's motion and a gamepad's sticks become the frame's input.
/// </summary>
public sealed class InputSettings
{
    /// <summary>
    /// How many times the mouse's motion is multiplied: 2 moves twice as far.
    /// </summary>
    public float MouseSensitivity { get; set; } = 1;

    /// <summary>
    /// Seconds over which the mouse's motion eases in, which steadies a jittery mouse and makes it lag; 0 is raw.
    /// </summary>
    public float MouseSmoothingSec { get; set; }

    /// <summary>
    /// How far a gamepad's stick moves from its centre before it counts, as a part of its full deflection.
    /// </summary>
    public float StickDeadZone { get; set; } = 0.15f;

    /// <summary>
    /// The power a stick's deflection past its dead zone is raised to: 1 is linear, and more gives finer control near
    /// the centre and the same speed at full deflection.
    /// </summary>
    public float StickCurve { get; set; } = 1;
}
