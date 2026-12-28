namespace Magic.Gem;

/// <summary>
/// The code of the gems of one run, as the host loaded it. Dispose it after the gems end, to unload the code.
/// </summary>
internal sealed class GemCode(IReadOnlyList<RegisteredGem> gems, Action unload) : IDisposable
{
    /// <summary>
    /// The gems in the order that the run makes them.
    /// </summary>
    public IReadOnlyList<RegisteredGem> Gems => gems;

    public void Dispose() => unload();
}
