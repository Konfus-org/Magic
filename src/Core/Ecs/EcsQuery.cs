namespace Magic.Ecs;

/// <summary>
/// The chunks that a query or a mutation of <see cref="IEcs"/> gives to a <c>foreach</c> loop.
/// </summary>
/// <remarks>
/// A chunk written after the query has a <c>Written</c> above its <see cref="Version"/>, so a reader that keeps the
/// version can skip the chunks that did not change. <see cref="IEcs.Query()"/> and the mutations give the version 0. It
/// is a ref struct, so no code can keep a walk for later: a mutation marks its chunks written when the call returns it.
/// </remarks>
public readonly ref struct EcsQuery<TChunk>(IEnumerable<TChunk> chunks, long version)
    where TChunk : allows ref struct
{
    public long Version { get; } = version;

    public IEnumerator<TChunk> GetEnumerator() => chunks.GetEnumerator();
}
