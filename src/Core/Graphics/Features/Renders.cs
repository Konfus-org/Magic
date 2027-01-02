using Magic.Graphics.Graph;

namespace Magic.Graphics.Features;

/// <summary>
/// A render feature of a part of a gem that takes nothing from other gems and makes nothing for them, as
/// <c>gem.Render</c> registers it.
/// </summary>
/// <remarks>
/// <para>
/// Core calls it on the render thread once a frame, after the features that make something, from what <c>LateUpdate</c>
/// last gave. The GPU frame can run more or less often than the game thread's frames.
/// </para>
/// <para>
/// Tell <see cref="RenderFrame.Fail"/> what cannot be recorded, and go on. A feature that throws fails the frame, and
/// Core runs it again after a pause.
/// </para>
/// </remarks>
public delegate void Renders(in RenderFrame frame, RenderGraph graph);

/// <summary>
/// A render feature, as <see cref="Renders"/>, that draws from what other gems made.
/// </summary>
/// <remarks>
/// Core calls it after each feature whose output it takes, and not in a frame that lacks an input that it takes with
/// <see cref="FeatureInputs.Get{T}"/>.
/// </remarks>
/// <typeparam name="TInput">
/// One output of another feature, or a record of other features' outputs that the gem's registration builds from
/// <see cref="FeatureInputs"/>.
/// </typeparam>
public delegate void RendersFrom<TInput>(in RenderFrame frame, RenderGraph graph, in TInput input)
    where TInput : struct;

/// <summary>
/// A render feature, as <see cref="Renders"/>, that makes what other gems take.
/// </summary>
/// <remarks>
/// It returns what it made this frame, or null when it made nothing. Then no feature that needs it renders this frame.
/// </remarks>
/// <typeparam name="TOutput">What it makes: one type, given to the features that take it.</typeparam>
public delegate TOutput? RendersInto<TOutput>(in RenderFrame frame, RenderGraph graph)
    where TOutput : struct;

/// <summary>
/// A render feature that takes as <see cref="RendersFrom{TInput}"/> and makes as <see cref="RendersInto{TOutput}"/>.
/// </summary>
/// <typeparam name="TInput">As <see cref="RendersFrom{TInput}"/>'s.</typeparam>
/// <typeparam name="TOutput">As <see cref="RendersInto{TOutput}"/>'s.</typeparam>
public delegate TOutput? Renders<TInput, TOutput>(in RenderFrame frame, RenderGraph graph, in TInput input)
    where TInput : struct
    where TOutput : struct;
