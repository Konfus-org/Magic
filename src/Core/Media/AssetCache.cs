using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Media;

/// <summary>
/// Keeps what is slow to make, such as an asset's import or a compiled shader, so a later run reads it and does not
/// make it again.
/// </summary>
/// <remarks>
/// <para>
/// Each entry is a type of thing under a key: the id of what it was made from, an asset's id or a hash for what is not
/// an asset, such as a shader's source. An entry was made from one version of its source: a hash of the asset's file,
/// of the settings it was made with, and of anything else that would change it. Read with another version, it is dirty:
/// the read fails, and the caller makes it again and writes it over the entry. Any thread.
/// </para>
/// <para>
/// Entries are files in one folder per machine, <c>Magic/Cache/&lt;project&gt;/&lt;Type&gt;/&lt;key&gt;</c> under the
/// user's local application data. Every checkout and copy of Magic that runs the project shares it, so each reads what
/// another made. Each project has its own folder, because the assets of two projects can share an id. An entry holds
/// the version it was made from and the <see cref="IAssetCacheFormat{T}.Version"/> of its type, then the bytes that its
/// <see cref="IAssetCacheFormat{T}"/> wrote. Nothing is kept in memory: the reader of an entry keeps what it needs.
/// </para>
/// <para>
/// A project can bring its entries with it: <c>Cache/&lt;Type&gt;/&lt;key&gt;</c> in the project's folder. They are
/// read before the machine's and never written, because the folder of an installed game can be read-only. An entry
/// there that was made from another version is dirty too, and the machine's entry is read, or made, in its place.
/// </para>
/// </remarks>
public sealed class AssetCache
{
    // The version that the entry was made from, then the Version of the type's format.
    private const int HeaderSize = sizeof(ulong) + sizeof(int);

    private static readonly TimeSpan _keptUnused = TimeSpan.FromDays(30);

    // The end of the newest write of each lane. Any thread swaps one in.
    private readonly Task[] _laneEnds = [.. Enumerable.Repeat(Task.CompletedTask, 64)];

    private readonly IFileSystem _files;

    // What this machine built from the assets of the projects, each in a folder of its name.
    private readonly string _caches;

    private readonly App _app;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private Project? _project;

    internal AssetCache(IFileSystem files, Folders folders, App app, TimeProvider time, Log log)
    {
        _files = files;
        _caches = folders.RelativeToUser("Cache");
        _app = app;
        _time = time;
        _log = log;
    }

    // Read first, and never written.
    private string ProjectCacheFolder => IFileSystem.Combine(IFileSystem.GetParent(Project.Path), "Cache");

    // Read after the cache folder of the project, and the only one written.
    private string UserCacheFolder => IFileSystem.Combine(_caches, Project.Name);

    // Kept when first asked: a project that opens as the run ends belongs to the next run.
    private Project Project =>
        _project ??= _app.Project ?? throw new InvalidOperationException("Nothing is cached until a project is open.");

    /// <summary>
    /// What is cached of <paramref name="key"/> as a <typeparamref name="T"/>, made from <paramref name="version"/>:
    /// from the project, else from the machine.
    /// </summary>
    /// <remarks>
    /// It fails when neither holds it, or when what they hold was made from another version or by another
    /// <see cref="IAssetCacheFormat{T}.Version"/>.
    /// </remarks>
    public async Task<Result<T>> ReadAsync<T>(
        ulong key,
        ulong version,
        IAssetCacheFormat<T> format,
        CancellationToken cancel
    )
    {
        Result<T> fromProject = await ReadEntryAsync(GetEntryFile<T>(ProjectCacheFolder, key), version, format, cancel)
            .ConfigureAwait(false);

        if (fromProject.Ok)
            return fromProject;

        // A hit marks the entry as used, so the sweep keeps it. When the mark fails, the entry is only made again
        // sooner.
        string file = GetEntryFile<T>(UserCacheFolder, key);
        Result<T> fromUser = await ReadEntryAsync(file, version, format, cancel).ConfigureAwait(false);
        if (fromUser.Ok)
            _ = _files.Touch(file);

        return fromUser;
    }

    /// <summary>
    /// Keeps <paramref name="value"/> as what is cached of <paramref name="key"/> as a <typeparamref name="T"/>, made
    /// from <paramref name="version"/>, in place of what was there.
    /// </summary>
    /// <remarks>
    /// A reader, or the next run after a crash, never finds half an entry. When it cannot keep the entry, it logs a
    /// warning, and the entry is made again next time.
    /// </remarks>
    public async Task WriteAsync<T>(
        ulong key,
        ulong version,
        T value,
        IAssetCacheFormat<T> format,
        CancellationToken cancel
    )
    {
        // The versions, then what the type's format writes.
        ArrayBufferWriter<byte> entry = new();
        Span<byte> header = entry.GetSpan(HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header, version);
        BinaryPrimitives.WriteInt32LittleEndian(header[sizeof(ulong)..], format.Version);
        entry.Advance(HeaderSize);
        format.Write(value, entry);

        string file = GetEntryFile<T>(UserCacheFolder, key);
        Result written = await WriteFileAsync(file, entry.WrittenMemory, cancel).ConfigureAwait(false);
        if (!written.Ok)
            _log.Warn($"{file} was not written, so it is made again next time: {written.Error}");
    }

    /// <summary>
    /// The bytes of the record <paramref name="name"/> in this user's cache folder for the project, or null when there
    /// is none, it cannot be read or no project is open.
    /// </summary>
    /// <remarks>
    /// A record is one file that a part keeps for itself, beside the entries and swept with them.
    /// </remarks>
    internal byte[]? ReadRecord(string name)
    {
        if (_project is null && _app.Project is null)
            return null;

        Result<byte[]> read = _files.ReadBytes(IFileSystem.Combine(UserCacheFolder, name));

        return read.Ok ? read.Value : null;
    }

    /// <summary>
    /// Keeps <paramref name="bytes"/> as the record <paramref name="name"/>, in place of what was there.
    /// </summary>
    /// <remarks>
    /// As <see cref="WriteAsync{T}"/>, a reader never finds half a record, and a failure only logs a warning. With no
    /// project open there is no cache folder, so nothing is kept, as <see cref="ReadRecord"/> finds nothing.
    /// </remarks>
    internal async Task WriteRecordAsync(string name, ReadOnlyMemory<byte> bytes)
    {
        if (_project is null && _app.Project is null)
            return;

        string file = IFileSystem.Combine(UserCacheFolder, name);
        Result written = await WriteFileAsync(file, bytes, CancellationToken.None).ConfigureAwait(false);
        if (!written.Ok)
            _log.Warn($"{file} was not written: {written.Error}");
    }

    /// <summary>
    /// Whether <see cref="ReadAsync{T}"/> finds <paramref name="key"/> cached as a <typeparamref name="T"/>, made from
    /// <paramref name="version"/>.
    /// </summary>
    /// <remarks>
    /// It reads only the start of the entry, so it is also true for an entry whose bytes the read refuses.
    /// </remarks>
    internal bool Has<T>(ulong key, ulong version, IAssetCacheFormat<T> format)
    {
        if (IsEntryOf(GetEntryFile<T>(ProjectCacheFolder, key), version, format))
            return true;

        // A hit marks the entry as used, as a read does.
        string file = GetEntryFile<T>(UserCacheFolder, key);
        if (!IsEntryOf(file, version, format))
            return false;

        _ = _files.Touch(file);

        return true;
    }

    // Deletes the entries of every project that no run used for 30 days, then the empty folders. Any thread.
    internal void Sweep()
    {
        if (!_files.DirectoryExists(_caches))
            return;

        Result<string[]> entries = _files.EnumerateFiles(_caches, "*", recursive: true);
        if (!entries.Ok)
        {
            _log.Warn($"{_caches} was not swept: {entries.Error}");

            return;
        }

        long usedSince = (_time.GetUtcNow() - _keptUnused).UtcTicks;
        foreach (string entry in entries.Value)
        {
            if (_files.ReadStamp(entry) is { Ok: true, Value: { } stamp } && stamp.Ticks < usedSince)
                _ = _files.Delete(entry);
        }

        // Each type folder, then its project's, that holds nothing now: the disk refuses to delete a folder that holds
        // something, such as an entry that a run writes as the sweep goes.
        if (_files.EnumerateDirectories(_caches) is not { Ok: true, Value: { } projects })
            return;

        foreach (string project in projects)
        {
            Result<string[]> types = _files.EnumerateDirectories(project);
            foreach (string type in types.Ok ? types.Value : [])
            {
                _ = _files.Delete(type);
            }

            _ = _files.Delete(project);
        }
    }

    // Waits a short time for the writes in progress, which are the ends of the lanes: a write that the run leaves
    // half done is a temporary file that the next run ignores, and the wait keeps the entries that are nearly written.
    [SuppressMessage(
        "Usage",
        "VSTHRD002:Avoid problematic synchronous waits",
        Justification = "The host ends the run on its own thread, with no context to deadlock, and waits at most 5 s."
    )]
    internal void WaitForWrites() => _ = Task.WhenAll(_laneEnds).Wait(TimeSpan.FromSeconds(5));

    private static string GetEntryFile<T>(string folder, ulong key) =>
        IFileSystem.Combine(folder, typeof(T).Name, key.ToString(CultureInfo.InvariantCulture));

    // Whether entry starts with the header of an entry made from version in format.
    private static bool IsMadeFrom<T>(ReadOnlySpan<byte> entry, ulong version, IAssetCacheFormat<T> format) =>
        entry.Length >= HeaderSize
        && BinaryPrimitives.ReadUInt64LittleEndian(entry) == version
        && BinaryPrimitives.ReadInt32LittleEndian(entry[sizeof(ulong)..]) == format.Version;

    // Windows refuses two replaces of one file at the same time. A file hashes to one of a fixed set of lanes, and each
    // write of a lane waits for the end of the write before it: a queue that holds nothing to dispose.
    private async Task<Result> WriteFileAsync(string file, ReadOnlyMemory<byte> bytes, CancellationToken cancel)
    {
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(file) & int.MaxValue;
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task before = Interlocked.Exchange(ref _laneEnds[hash % _laneEnds.Length], ended.Task);
        await before.ConfigureAwait(false);
        try
        {
            return await _files.WriteBytesAsync(file, bytes, cancel).ConfigureAwait(false);
        }
        finally
        {
            ended.SetResult();
        }
    }

    // Whether file is an entry made from version in format, by its header alone.
    private bool IsEntryOf<T>(string file, ulong version, IAssetCacheFormat<T> format) =>
        _files.FileExists(file)
        && _files.ReadBytes(file, HeaderSize) is { Ok: true, Value: { } header }
        && IsMadeFrom(header, version, format);

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Bytes a type's format cannot read, whatever it throws, are dirty: they are made again."
    )]
    private async Task<Result<T>> ReadEntryAsync<T>(
        string file,
        ulong version,
        IAssetCacheFormat<T> format,
        CancellationToken cancel
    )
    {
        // The check is only to skip the cost of a refused read: a file gone between it and the read is a failed read.
        if (!_files.FileExists(file))
            return Result.Failure($"nothing is cached at {file}.");

        Result<byte[]> read = await _files.ReadBytesAsync(file, cancel).ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure($"{file} was not read: {read.Error}");

        // The header: the version it was made from, and its type's format's. A dirty entry is left for the write that
        // follows to replace: deleting it here would collide with another reader of the same entry, and it is never
        // read as valid anyway.
        byte[] entry = read.Value;
        if (!IsMadeFrom(entry, version, format))
            return Result.Failure($"{file} is dirty: it was made from something else.");

        // Then the bytes the type's format wrote.
        try
        {
            return format.Read(entry.AsSpan(HeaderSize));
        }
        catch (Exception ex)
        {
            return Result.Failure($"{file} is dirty: its bytes are not a {typeof(T).Name}: {ex.Message}");
        }
    }
}
