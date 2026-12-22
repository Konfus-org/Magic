using Magic.Debugging;
using Magic.Ecs;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;

namespace Magic.ImGuiDebugUI;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.ImGuiDebugUISettings, "Debug")
            .Provides(static _ => new ScreenText())
            .Provides(static services => new DebugUI(
                services.Get<ImGuiDebugUISettings>(),
                services.Get<App>(),
                services.Get<IEcs>(),
                services.Get<ScreenText>(),
                services.Find<IInput>(),
                services.Find<IClipboard>()
            ))
            .Provides<IDebugUI>(static services => services.Get<DebugUI>())
            .Provides(static services => new Renderer(services.Get<Assets>(), services.Get<DebugUI>()))
            .Update(static services => services.Get<DebugUI>().BeginFrame)
            .LateUpdate(static services => services.Get<DebugUI>().EndFrame)
            .LateUpdate(static services => services.Get<Renderer>().Publish)
            .Render(static services => services.Get<Renderer>());
}
