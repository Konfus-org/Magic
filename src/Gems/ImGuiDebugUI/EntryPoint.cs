using Magic.Ecs;
using Magic.Graphics.Resources;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// The gem: the debug UI, drawn with Dear ImGui.
/// </summary>
/// <remarks>
/// <see cref="DebugUI"/> holds ImGui's frame from Update to LateUpdate, so the widgets that gems after this one make in
/// their Update go into it. <see cref="Renderer"/> draws each frame over the window's image.
/// <see cref="ScreenText"/> holds the text over the game, and gets the lines logged to show on screen.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    public EntryPoint(
        ImGuiDebugUISettings settings,
        App app,
        Assets assets,
        IEcs ecs,
        GpuResources gpu,
        IInput? input = null,
        IClipboard? clipboard = null
    )
    {
        Settings = settings;
        ScreenText = new ScreenText();
        DebugUI = new DebugUI(settings, app, ecs, ScreenText, input, clipboard);
        Track(DebugUI);
        Renderer = new Renderer(assets, gpu);
    }

    /// <summary>
    /// How big the debug UI draws. Game thread.
    /// </summary>
    public ImGuiDebugUISettings Settings { get; }

    public DebugUI DebugUI { get; }

    public ScreenText ScreenText { get; }

    public Renderer Renderer { get; }

    public void Update(in Frame frame) => DebugUI.BeginFrame(frame);

    public void LateUpdate(in Frame frame)
    {
        DebugUI.EndFrame(frame);
        Renderer.Publish(frame.Index, DebugUI.IsEnabled);
    }
}
