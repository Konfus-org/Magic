using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.DebugTools;

/// <summary>
/// The gem that shows the debug lines: the frame rate and the memory, the debug view that shows, and what a load of
/// the world does.
/// </summary>
/// <remarks>
/// It needs the gem that gives the debug UI. A project lists it after that gem, so that its lines are the first of
/// each frame.
/// </remarks>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.DebugToolsSettings, "Debug.Tools")
            .Provides(static services => new DebugLines(
                services.Get<DebugToolsSettings>(),
                services.Get<IDebugUI>(),
                services.Get<World>(),
                services.Get<DebugViews>(),
                services.Get<Metrics>(),
                services.Find<IInput>()
            ))
            .LateUpdate(static services => services.Get<DebugLines>().Report);
}
