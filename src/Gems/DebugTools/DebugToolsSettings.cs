using Magic.Input;
using Magic.Projects;

namespace Magic.DebugTools;

/// <summary>
/// The line of the frame rate and the memory: whether it shows, and the key that shows and hides it.
/// </summary>
public sealed class DebugToolsSettings
{
    /// <summary>
    /// The key that shows and hides the line of the frame rate and the memory.
    /// </summary>
    public Control CounterKey { get; set; } = Control.KeyF1;

    /// <summary>
    /// Whether the line of the frame rate, the frame time and the memory shows.
    /// </summary>
    /// <remarks>
    /// It shows from the start in a Debug build. It is state of the run.
    /// </remarks>
#if DEBUG
    [NotSaved]
    public bool IsCounterShown { get; set; } = true;
#else
    [NotSaved]
    public bool IsCounterShown { get; set; }
#endif
}
