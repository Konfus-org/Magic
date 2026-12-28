namespace Magic.Gem;

/// <summary>
/// The gems of one run with their code loaded, before a gem is made. Dispose it after the gems end, to unload the code.
/// </summary>
internal sealed class LoadedGems(IReadOnlyList<RegisteredGem> gems, Action unload) : IDisposable
{
    /// <summary>
    /// The gems in the order that the run makes them.
    /// </summary>
    public IReadOnlyList<RegisteredGem> Gems => gems;

    public void Dispose() => unload();
}
