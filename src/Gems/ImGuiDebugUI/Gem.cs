using Magic.Debugging;
using Magic.Ecs;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;

namespace Magic.ImGuiDebugUI;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(ImGuiDebugUIJson.Default);
        gem.Settings(ImGuiDebugUIJson.Default.ImGuiDebugUISettings);
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<ImGuiDebugUISettings>(),
                services.Get<App>(),
                services.Get<Assets>(),
                services.Get<IEcs>(),
                services.Find<IInput>(),
                services.Find<IClipboard>()
            ))
            .Provides<IDebugUI>(static made => made.DebugUI)
            .LogSink(static made => made.ScreenText)
            .Step(static made => made.Renderer);
    }
}
