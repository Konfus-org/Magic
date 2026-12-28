using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Platform;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.Graphics.Output;

/// <summary>
/// The cover of one color that hides the window while a load replaces the world, so that nothing half ready shows.
/// </summary>
/// <remarks>
/// It fades in when the world hides and fades out when the world shows. A run with no window shows nothing, so its
/// cover changes at once.
/// </remarks>
internal sealed class Cover(
    World world,
    FrameHandoff frames,
    Threads threads,
    IWindow? window,
    OutputSettings settings,
    TimeProvider time
) : IHookIntoDomainLoading
{
    private float _opacity;

    /// <summary>
    /// How much the cover hides the window: 0 shows the window, 1 hides it.
    /// </summary>
    /// <remarks>
    /// It is 0 outside a load, also after a load that ended half way. Any thread.
    /// </remarks>
    public float Opacity => world.IsLoading ? Volatile.Read(ref _opacity) : 0;

    // A load starts with no cover, also after a load that ended behind the cover.
    public Task OnDomainReadAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
    {
        Volatile.Write(ref _opacity, 0);

        return Task.CompletedTask;
    }

    public Task OnWorldHidingAsync(bool isAtOnce, CancellationToken cancel) => FadeAsync(1, isAtOnce, cancel);

    // The cover goes once a frame of what the world holds now is drawn, so the fade shows nothing that left.
    public async Task OnWorldShowingAsync(CancellationToken cancel)
    {
        await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
        await FadeAsync(0, false, cancel).ConfigureAwait(false);
    }

    // Fades the cover frame by frame, from what it is now.
    private async Task FadeAsync(float to, bool isAtOnce, CancellationToken cancel)
    {
        float from = Volatile.Read(ref _opacity);
        double fadeSec = settings.CoverFadeSec;
        long start = time.GetTimestamp();
        float done = 0;
        while (!isAtOnce && window is not null && from != to && fadeSec > 0 && done < 1)
        {
            Volatile.Write(ref _opacity, float.Lerp(from, to, done));
            cancel.ThrowIfCancellationRequested();
            await threads.EnterNext(EngineThread.Game);
            done = (float)(time.GetElapsedTime(start).TotalSeconds / fadeSec);
        }

        Volatile.Write(ref _opacity, to);
    }
}
