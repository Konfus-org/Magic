using Magic.Graphics.Output;
using Magic.Projects;

namespace Magic.Graphics.Steps;

/// <summary>
/// One frame as a render step sees it: its clocks, the view that the step runs for, and what failed in it.
/// </summary>
/// <remarks>
/// Core gives it to each <c>Render</c>. Use it only on the render thread, and only in the call that it was given to.
/// </remarks>
public readonly record struct RenderFrame
{
    private readonly Frame _frame;

    private readonly RenderSteps _renderSteps;

    internal RenderFrame(in Frame frame, int? view, DebugView? debugView, RenderSteps renderSteps)
    {
        _frame = frame;
        _renderSteps = renderSteps;
        OwnView = view;
        DebugView = debugView;
    }

    /// <inheritdoc cref="Frame.Index"/>
    public uint Index => _frame.Index;

    /// <inheritdoc cref="Frame.AppSec"/>
    public double AppSec => _frame.AppSec;

    /// <inheritdoc cref="Frame.AppDeltaSec"/>
    public double AppDeltaSec => _frame.AppDeltaSec;

    /// <summary>
    /// The view that the step runs for, from 0 (<see cref="RenderViews"/>); 0 in a step that runs once a frame.
    /// </summary>
    /// <remarks>
    /// A gem keeps what it holds for each view by this.
    /// </remarks>
    public int View => OwnView ?? 0;

    /// <summary>
    /// The debug view that the window shows in place of the finished picture; null for the finished picture.
    /// </summary>
    /// <remarks>
    /// It is the same for each step and each view of the frame. A step that registered it draws it, and a step that
    /// did not draws as it does for the finished picture. A step does work for its own views only while one shows.
    /// </remarks>
    public DebugView? DebugView { get; }

    /// <summary>
    /// What failed in this frame, each one time, in the order first told to <see cref="Fail"/>.
    /// </summary>
    /// <remarks>
    /// Read it late in the frame, after the other gems have recorded.
    /// </remarks>
    public ReadOnlySpan<(RenderFailure Kind, string What)> Failures => _renderSteps.Failures;

    /// <summary>
    /// Whether an ask or an upload of this step failed in this run, so that the step lacks what it uses.
    /// </summary>
    /// <remarks>
    /// The render graph sets it and tells the frame: a failed ask with the name of the gem, and a failed upload as
    /// uploads that are dropped. A step reads it after its asks and before it records its passes, and returns when it
    /// is true.
    /// </remarks>
    public bool LacksResource => _renderSteps.LacksResource;

    /// <summary>
    /// The view that an ask with this frame gives a resource of its own, or none for what the views share.
    /// </summary>
    internal int? OwnView { get; }

    /// <summary>
    /// This frame with no view: an ask with it gives the one resource that the views share.
    /// </summary>
    public RenderFrame ForAllViews() => new(_frame, null, DebugView, _renderSteps);

    /// <summary>
    /// This frame for the view <paramref name="view"/>: an ask with it gives that view's resource, such as a map around
    /// the camera that a capture view shares (<see cref="Views.RenderView.CaptureOf"/>).
    /// </summary>
    public RenderFrame ForView(int view) => new(_frame, view, DebugView, _renderSteps);

    /// <summary>
    /// Tells that <paramref name="what"/> failed in this frame, so that it shows in the picture.
    /// </summary>
    /// <remarks>
    /// <paramref name="what"/> is a short constant text, such as "Shadows are not traced". The first failed frame after
    /// a good one logs it one time, with <paramref name="reason"/>, the full error. Tell it in each frame that fails,
    /// and try again in the next.
    /// </remarks>
    public void Fail(RenderFailure kind, string what, string reason) => _renderSteps.Fail(kind, what, reason);

    // Tells that an ask of this step failed with the reason, so that the step lacks a resource.
    internal void FailAsk(string reason) => _renderSteps.FailAsk(reason);

    // Tells that a shader that this step runs was not built.
    internal void FailShader() => _renderSteps.FailShader();
}
