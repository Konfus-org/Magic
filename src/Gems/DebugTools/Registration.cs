using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Worlds;

namespace Magic.DebugTools;

public static class Registration
{
    // It needs the gem that gives the debug UI. A project lists it after that gem, so that its lines are the first of
    // each frame.
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.DebugToolsSettings, "Debug.Tools")
            .Provides(static services => new DebugLines(
                services.Get<DebugToolsSettings>(),
                services.Get<IDebugUI>(),
                services.Get<World>(),
                services.Get<DebugViews>(),
                services.Get<Metrics>(),
                services.Find<IInput>(),
                services.Get<TimeProvider>()
            ))
            .LateUpdate(static services => services.Get<DebugLines>().Report);
}
