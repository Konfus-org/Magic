using System.Collections;

namespace Magic.Gem;

// The gems of one run with their code loaded, before a gem is made, in the order that the run makes them. Dispose it
// after the gems end, to unload the code.
internal sealed class LoadedGems(IReadOnlyList<LoadedGem> gems, Action unload) : IReadOnlyList<LoadedGem>, IDisposable
{
    public int Count => gems.Count;

    public LoadedGem this[int index] => gems[index];

    public void Dispose() => unload();

    public IEnumerator<LoadedGem> GetEnumerator() => gems.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
