using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics;

/// <summary>
/// Core's output: it shows each view's picture in its part of the window or its render texture, saves the screenshots
/// asked for, and draws the cover of a load and the failure banner over the window.
/// </summary>
/// <remarks>
/// It has three render steps: the start of the frame, after the scene, which fills the window with black; the show,
/// once for each view, which picks what the view shows from the pictures that the rendering gems made of it, its
/// finished picture or the image of a debug view; and the end of the frame, last.
/// <see cref="Ask"/> takes the screenshots that the game thread asks for. The steps run on the render thread.
/// </remarks>
internal sealed class OutputStep : Disposable, IRenderFrom<OutputStart>, IRenderFrom<ShowInputs>, IRender
{
    /// <summary>
    /// The owner of the output's debug view, the first part of its key.
    /// </summary>
    private const string Owner = "Output";

    private readonly Output _output;

    private readonly FailureBanner _banner;

    private readonly EventCoordinator _events;

    private readonly DebugView _fontView = new(
        Owner,
        "BannerFont",
        "The picture, with one line of the failure banner's font."
    );

    private readonly DebugView _depthView = new(Owner, "Depth", "The distance to the nearest surface.");

    private readonly DebugView _velocityView = new(Owner, "Velocity", "The motion of each pixel.");

    private readonly ViewSettings _settings;

    /// <summary>
    /// The light that lights the world in this frame, as Core's scene picked it, for the colour of the cover.
    /// </summary>
    private SceneSun? _sun;

    private bool _hasShown;

    public OutputStep(
        Assets assets,
        IGraphicsApi gpu,
        GpuTextures textures,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        ViewSettings settings
    )
    {
        _events = events;
        _settings = settings;
        _output = new Output(assets, gpu, textures, files);
        _banner = new FailureBanner(assets, gpu);
        Track(_banner);
        Track(debugViews.Register(_fontView));
        Track(debugViews.Register(_depthView));
        Track(debugViews.Register(_velocityView));
    }

    /// <summary>
    /// Takes the screenshots that this frame's events ask for. Game thread.
    /// </summary>
    public void Ask(in Projects.Frame frame) => _output.Ask(frame);

    /// <summary>
    /// The start of the frame: takes the screenshots and the cover, and fills the window with black.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in OutputStart input)
    {
        _sun = input.Scene.Sun;
        _output.Prepare(input.Scene.Frame, graph, frame);
    }

    /// <summary>
    /// The show: what the view shows, into its part of the window or its render texture. It shows its finished
    /// picture, or the image of a debug view. The finished picture, or a view of light, goes through the post effects;
    /// a view of data shows as it is.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in ShowInputs input)
    {
        GpuTexture light = input.Resolved?.Color ?? input.Lit.Color;
        (GpuTexture picture, OutputMode mode) = input switch
        {
            _ when frame.DebugView == _depthView => (input.View.Depth, OutputMode.Depth),
            { GBuffer: { } gbuffer } when frame.DebugView == _velocityView => (gbuffer.Motion, OutputMode.Velocity),
            _ when frame.DebugView?.Surface is { Kind: not SurfaceDebugKind.Light } surface => (
                input.Lit.Color,
                surface.Kind == SurfaceDebugKind.SurfaceValue ? OutputMode.RawValue : OutputMode.Raw
            ),
            { Display: { } display } => (display.Color, OutputMode.Display),
            _ => (light, OutputMode.Clamped),
        };
        Result shown = _output.Show(graph, input.View, picture, mode, light, _settings.DepthViewFar);
        if (!shown.Ok)
        {
            frame.Fail(RenderFailure.Pass, "A view is not shown", shown.Error);

            return;
        }

        // The console's wait holds until the first view is shown.
        if (!_hasShown)
        {
            _hasShown = true;
            _events.Publish(new FirstFrameDrawn());
        }
    }

    /// <summary>
    /// The end of the frame: the screenshots, the cover of a load and the frame's failures, over the window.
    /// </summary>
    void IRender.Render(in RenderFrame frame, RenderGraph graph)
    {
        _output.Finish(graph, _sun);
        _banner.Record(graph, frame, frame.DebugView == _fontView);
    }
}

/// <summary>
/// What the output's start takes: Core's scene of the frame.
/// </summary>
internal readonly record struct OutputStart(GpuScene Scene);

/// <summary>
/// What the output's show takes for one view: the view, its lit picture, and what the other rendering gems made of it
/// when they are listed: its G-buffer, its picture after a resolve and its picture for the display.
/// </summary>
internal readonly record struct ShowInputs(
    RenderView View,
    LitPicture Lit,
    GBuffer? GBuffer,
    ResolvedPicture? Resolved,
    DisplayPicture? Display
);
