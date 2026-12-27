using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// A gem's part that prepares a domain for ever, so that a world that opens one goes on loading.
/// </summary>
public sealed class EndlessLoad : IHookIntoDomainLoading
{
    /// <summary>
    /// Whether a load has come to this part.
    /// </summary>
    public bool IsWaitedFor { get; private set; }

    /// <inheritdoc/>
    public Task OnDomainLoadingAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
    {
        IsWaitedFor = true;

        return new TaskCompletionSource().Task;
    }
}
