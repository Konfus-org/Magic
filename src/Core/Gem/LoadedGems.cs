using System.Collections;

namespace Magic.Gem;

/// <summary>
/// The gems of one run with their code loaded, before a gem is made, in the order that the run makes them. Dispose
/// it after the gems end, to unload the code.
/// </summary>
internal sealed class LoadedGems(IReadOnlyList<RegisteredGem> gems, Action unload)
    : IReadOnlyList<RegisteredGem>,
        IDisposable
{
    public int Count => gems.Count;

    public RegisteredGem this[int index] => gems[index];

    public void Dispose() => unload();

    public IEnumerator<RegisteredGem> GetEnumerator() => gems.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
