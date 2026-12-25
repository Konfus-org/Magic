using System.Collections.Immutable;
using Magic.Files;

namespace Magic.Media.Pipeline;

/// <summary>
/// The records of the imports of a run: which assets each import names.
/// </summary>
/// <remarks>
/// They are the assets that the asset it makes depends on. Each import starts its own record, which the reads of the
/// <see cref="JsonDialect"/> and the finds of <see cref="Assets"/> in its flow add to, also on other threads. An import
/// that another import waits for records its own. A read outside an import records nothing.
/// </remarks>
internal sealed class HandleRecords
{
    private readonly AsyncLocal<HandleRecord?> _current = new();

    /// <summary>
    /// Starts the record of the import that runs in the calling flow.
    /// </summary>
    public HandleRecord Start()
    {
        HandleRecord started = new();
        _current.Value = started;

        return started;
    }

    /// <summary>
    /// Adds <paramref name="id"/> to the record of the import that runs, when one does.
    /// </summary>
    /// <remarks>
    /// 0, no asset, is left out.
    /// </remarks>
    public void Add(ulong id)
    {
        if (id != 0)
            _current.Value?.Add(id);
    }
}

/// <summary>
/// The ids of the assets that one import names: each <see cref="AssetHandle{T}"/> that its JSON reads hold, and each
/// asset that it finds by path.
/// </summary>
internal sealed class HandleRecord
{
    private readonly Lock _lock = new();

    private readonly HashSet<ulong> _ids = [];

    /// <summary>
    /// The ids recorded so far.
    /// </summary>
    public ImmutableArray<ulong> Ids
    {
        get
        {
            lock (_lock)
            {
                return [.. _ids];
            }
        }
    }

    public void Add(ulong id)
    {
        lock (_lock)
        {
            _ids.Add(id);
        }
    }
}
