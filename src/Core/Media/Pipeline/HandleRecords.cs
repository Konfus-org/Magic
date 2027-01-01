using System.Collections.Concurrent;

namespace Magic.Media.Pipeline;

// The records of the imports of a run: which assets each import names.
// They are the assets that the asset it makes depends on. Each import starts its own record, which the reads of the
// JsonFormat and the finds of Assets in its flow add to, also on other threads. An import
// that another import waits for records its own. A read outside an import records nothing.
internal sealed class HandleRecords
{
    private readonly AsyncLocal<ConcurrentQueue<ulong>?> _current = new();

    // Starts the record of the import that runs in the calling flow: the id of each asset that the import names, each
    // AssetHandle{T} that its JSON reads hold and each asset that it finds by path.
    // An asset that the import names two times is in it two times.
    public ConcurrentQueue<ulong> Start() => _current.Value = new();

    // Adds id to the record of the import that runs, when one does.
    // 0, no asset, is left out.
    public void Add(ulong id)
    {
        if (id != 0)
            _current.Value?.Enqueue(id);
    }
}
