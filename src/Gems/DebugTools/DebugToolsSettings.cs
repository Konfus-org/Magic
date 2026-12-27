using Magic.Input;
using Magic.Setting;

namespace Magic.DebugTools;

/// <summary>
/// The line of the frame rate and the memory: whether it shows, and the key that shows and hides it.
/// </summary>
public sealed class DebugToolsSettings
{
    /// <summary>
    /// The key that shows and hides the line of the frame rate and the memory.
    /// </summary>
    public Control FrameRateKey { get; set; } = Control.KeyF1;

    /// <summary>
    /// Whether the line of the frame rate, the frame time and the memory shows.
    /// </summary>
    /// <remarks>
    /// It is state of the run.
    /// </remarks>
    [NotSaved]
    public bool IsFrameRateShown { get; set; }
}
