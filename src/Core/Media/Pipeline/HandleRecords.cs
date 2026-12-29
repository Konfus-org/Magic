using System.Collections.Concurrent;
using Magic.Files;

namespace Magic.Media.Pipeline;

/// <summary>
/// The records of the imports of a run: which assets each import names.
/// </summary>
/// <remarks>
/// They are the assets that the asset it makes depends on. Each import starts its own record, which the reads of the
/// <see cref="JsonFormat"/> and the finds of <see cref="Assets"/> in its flow add to, also on other threads. An import
/// that another import waits for records its own. A read outside an import records nothing.
/// </remarks>
internal sealed class HandleRecords
{
    private readonly AsyncLocal<ConcurrentQueue<ulong>?> _current = new();

    /// <summary>
    /// Starts the record of the import that runs in the calling flow: the id of each asset that the import names, each
    /// <see cref="AssetHandle{T}"/> that its JSON reads hold and each asset that it finds by path.
    /// </summary>
    /// <remarks>
    /// An asset that the import names two times is in it two times.
    /// </remarks>
    public ConcurrentQueue<ulong> Start() => _current.Value = new();

    /// <summary>
    /// Adds <paramref name="id"/> to the record of the import that runs, when one does.
    /// </summary>
    /// <remarks>
    /// 0, no asset, is left out.
    /// </remarks>
    public void Add(ulong id)
    {
        if (id != 0)
            _current.Value?.Enqueue(id);
    }
}
