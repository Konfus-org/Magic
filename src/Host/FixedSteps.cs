namespace Magic;

/// <summary>
/// The fixed steps that the simulation owes: each frame adds its time, and takes steps of one length until the
/// simulation has caught up.
/// </summary>
/// <remarks>
/// A frame takes at most <paramref name="maxSteps"/> steps. What the simulation owes past them is dropped, so a slow
/// frame does not make the next frames slower still.
/// </remarks>
internal sealed class FixedSteps(double stepSec, int maxSteps)
{
    private double _owedSec;

    private int _stepsLeft;

    /// <summary>
    /// How long one step is.
    /// </summary>
    public double StepSec => stepSec;

    /// <summary>
    /// The time of the simulation at the last step that was taken.
    /// </summary>
    public double Sec { get; private set; }

    /// <summary>
    /// Adds the time that the simulation moved in a frame to what it owes.
    /// </summary>
    public void Owe(double simDeltaSec)
    {
        _owedSec += simDeltaSec;
        _stepsLeft = maxSteps;
    }

    /// <summary>
    /// Takes one step from what the simulation owes. It gives false when the frame has no step left to take.
    /// </summary>
    public bool TryStep()
    {
        if (_stepsLeft > 0 && _owedSec >= stepSec)
        {
            _stepsLeft--;
            _owedSec -= stepSec;
            Sec += stepSec;

            return true;
        }

        if (_owedSec >= stepSec)
            _owedSec = 0;

        return false;
    }
}
