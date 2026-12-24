using Magic.Graphics.Graph;

namespace Magic.Graphics.Steps;

/// <summary>
/// A gem's step of the GPU frame that takes nothing from other gems and makes nothing for them.
/// </summary>
/// <remarks>
/// <para>
/// Core calls <see cref="Render"/> on the render thread once a frame, after every other form, from what
/// <c>LateUpdate</c> last gave. The GPU frame can run more or less often than the game thread's frames.
/// </para>
/// <para>
/// A step that takes or makes what other gems draw from implements <see cref="IRenderFrom{TInput}"/>,
/// <see cref="IRenderInto{TOutput}"/> or <see cref="IRender{TInput, TOutput}"/> instead. A part with more than one
/// step implements a form for each, and its gem registers each one with <c>gem.Render</c>.
/// </para>
/// <para>
/// Tell <see cref="RenderFrame.Fail"/> what cannot be recorded, and go on. A step that throws fails the frame, and
/// Core runs it again after a pause.
/// </para>
/// </remarks>
public interface IRender
{
    /// <summary>
    /// Records the gem's passes into <paramref name="graph"/>, each in its <see cref="RenderStage"/>.
    /// </summary>
    void Render(in RenderFrame frame, RenderGraph graph);
}

/// <summary>
/// A gem's step of the GPU frame, as <see cref="IRender"/>, that draws from what other gems made.
/// </summary>
/// <remarks>
/// Core calls it after each gem whose output it takes.
/// </remarks>
/// <typeparam name="TInput">
/// One output of another gem, or a record of other gems' outputs that the gem's registration builds from
/// <see cref="StepInputs"/>.
/// </typeparam>
public interface IRenderFrom<TInput>
    where TInput : struct
{
    /// <summary>
    /// Records the gem's passes into <paramref name="graph"/>. Core does not call it in a frame that lacks an input
    /// that it takes with <see cref="StepInputs.Get{T}"/>.
    /// </summary>
    void Render(in RenderFrame frame, RenderGraph graph, in TInput input);
}

/// <summary>
/// A gem's step of the GPU frame, as <see cref="IRender"/>, that makes what other gems take.
/// </summary>
/// <remarks>
/// Core gives what it returns to each gem that takes it.
/// </remarks>
/// <typeparam name="TOutput">
/// What it makes for other gems: one type, given to the gems that take it.
/// </typeparam>
public interface IRenderInto<TOutput>
    where TOutput : struct
{
    /// <summary>
    /// Records the gem's passes into <paramref name="graph"/> and returns what it made this frame.
    /// </summary>
    /// <remarks>
    /// Return null when it made nothing. Then no gem that needs it renders this frame.
    /// </remarks>
    TOutput? Render(in RenderFrame frame, RenderGraph graph);
}

/// <summary>
/// A gem's step of the GPU frame: <see cref="IRenderFrom{TInput}"/> and <see cref="IRenderInto{TOutput}"/> in one.
/// </summary>
/// <typeparam name="TInput">As <see cref="IRenderFrom{TInput}"/>'s.</typeparam>
/// <typeparam name="TOutput">As <see cref="IRenderInto{TOutput}"/>'s.</typeparam>
public interface IRender<TInput, TOutput>
    where TInput : struct
    where TOutput : struct
{
    /// <summary>
    /// Records the gem's passes into <paramref name="graph"/> and returns what it made this frame.
    /// </summary>
    /// <remarks>
    /// Return null when it made nothing. Then no gem that needs it renders this frame. Core does not call it in a frame
    /// that lacks an input that it takes with <see cref="StepInputs.Get{T}"/>.
    /// </remarks>
    TOutput? Render(in RenderFrame frame, RenderGraph graph, in TInput input);
}

/// <summary>
/// A render step of a part of a gem that takes nothing from other gems and makes nothing for them, as
/// <c>gem.Render</c> registers it.
/// </summary>
/// <remarks>
/// <para>
/// Core calls it on the render thread once a frame, after the steps that make something, from what <c>LateUpdate</c>
/// last gave. The GPU frame can run more or less often than the game thread's frames.
/// </para>
/// <para>
/// Tell <see cref="RenderFrame.Fail"/> what cannot be recorded, and go on. A step that throws fails the frame, and
/// Core runs it again after a pause.
/// </para>
/// </remarks>
public delegate void Renders(in RenderFrame frame, RenderGraph graph);

/// <summary>
/// A render step, as <see cref="Renders"/>, that draws from what other gems made. Core calls it after each step
/// whose output it takes, and not in a frame that lacks an input that it takes with <see cref="StepInputs.Get{T}"/>.
/// </summary>
/// <typeparam name="TInput">
/// One output of another step, or a record of other steps' outputs that the gem's registration builds from
/// <see cref="StepInputs"/>.
/// </typeparam>
public delegate void RendersFrom<TInput>(in RenderFrame frame, RenderGraph graph, in TInput input)
    where TInput : struct;

/// <summary>
/// A render step, as <see cref="Renders"/>, that makes what other gems take. It returns what it made this frame, or
/// null when it made nothing. Then no step that needs it renders this frame.
/// </summary>
/// <typeparam name="TOutput">What it makes: one type, given to the steps that take it.</typeparam>
public delegate TOutput? RendersInto<TOutput>(in RenderFrame frame, RenderGraph graph)
    where TOutput : struct;

/// <summary>
/// A render step that takes as <see cref="RendersFrom{TInput}"/> and makes as <see cref="RendersInto{TOutput}"/>.
/// </summary>
/// <typeparam name="TInput">As <see cref="RendersFrom{TInput}"/>'s.</typeparam>
/// <typeparam name="TOutput">As <see cref="RendersInto{TOutput}"/>'s.</typeparam>
public delegate TOutput? Renders<TInput, TOutput>(in RenderFrame frame, RenderGraph graph, in TInput input)
    where TInput : struct
    where TOutput : struct;
