using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Magic.Files;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A file system in memory, so that a test reads and writes no disk.
/// </summary>
/// <remarks>
/// Any thread can use it. A folder exists when it was created or when a file is in it. The time of a write is a count
/// of the writes, not the clock, so each write gives its file a newer stamp. A path is the same with either separator.
/// </remarks>
public sealed class MemoryFileSystem : IFileSystem
{
    // The time of the first write. Each later write is one second after the one before it.
    private static readonly DateTime _firstWrite = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // Everything on the disk. A change writes a new value whole, so a reader on another thread sees no half of it.
    private Disk _disk = new(
        ImmutableSortedDictionary.Create<string, Entry>(StringComparer.Ordinal),
        ImmutableSortedSet.Create<string>(StringComparer.Ordinal),
        0
    );

    /// <inheritdoc/>
    public bool FileExists(string path) => Volatile.Read(ref _disk).Files.ContainsKey(Normalize(path));

    /// <inheritdoc/>
    public bool DirectoryExists(string path) => Volatile.Read(ref _disk).HasFolder(Normalize(path));

    /// <inheritdoc/>
    public Result<(long Length, long Ticks)> ReadStamp(string path) =>
        Find(path) is { } entry ? Result.Success(((long)entry.Bytes.Length, entry.Ticks)) : CreateMissing(path);

    /// <inheritdoc/>
    public Result Touch(string path)
    {
        string key = Normalize(path);
        bool isFound = false;
        ImmutableInterlocked.Update(
            ref _disk,
            disk =>
            {
                isFound = disk.Files.TryGetValue(key, out Entry entry);

                return isFound ? disk.Write(key, entry.Path, entry.Bytes) : disk;
            }
        );

        return isFound ? Result.Success() : CreateMissing(path);
    }

    /// <inheritdoc/>
    public Result CreateDirectory(string path)
    {
        string folder = Normalize(path);
        ImmutableInterlocked.Update(ref _disk, disk => disk with { Folders = disk.Folders.Add(folder) });

        return Result.Success();
    }

    /// <inheritdoc/>
    public Result<string[]> EnumerateFiles(string path, string searchPattern, bool recursive)
    {
        string folder = Normalize(path);
        Disk disk = Volatile.Read(ref _disk);
        if (!disk.HasFolder(folder))
            return CreateMissing(path);

        return Result.Success<string[]>([
            .. disk
                .Files.Where(file =>
                    IsUnder(file.Key, folder)
                    && (recursive || GetParent(file.Key) == folder)
                    && Matches(GetName(file.Key), searchPattern)
                )
                .Select(static file => file.Value.Path),
        ]);
    }

    /// <inheritdoc/>
    public Result<string[]> EnumerateDirectories(string path)
    {
        string folder = Normalize(path);
        Disk disk = Volatile.Read(ref _disk);
        if (!disk.HasFolder(folder))
            return CreateMissing(path);

        // Each folder that was created, and each folder that a file is in, when it is one level under the path.
        IEnumerable<string> known = disk.Folders.Concat(disk.Files.Keys.Select(GetParent));
        HashSet<string> children = [with(StringComparer.Ordinal)];
        foreach (string under in known.Where(known => IsUnder(known, folder)))
        {
            int end = under.IndexOf('/', folder.Length + 1, StringComparison.Ordinal);
            children.Add(end < 0 ? under : under[..end]);
        }

        return Result.Success<string[]>([.. children.Select(child => IFileSystem.Combine(path, GetName(child)))]);
    }

    /// <inheritdoc/>
    public Result<string[]> ReadLines(string path)
    {
        Result<string> text = ReadText(path);
        if (!text.Ok)
            return Result.Failure(text.Error);

        List<string> lines = [];
        using StringReader reader = new(text.Value);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return Result.Success<string[]>([.. lines]);
    }

    /// <inheritdoc/>
    public Result<byte[]> ReadBytes(string path) => ReadBytes(path, int.MaxValue);

    /// <inheritdoc/>
    public Result<byte[]> ReadBytes(string path, int count) =>
        Find(path) is { } entry
            ? Result.Success(entry.Bytes[..Math.Min(count, entry.Bytes.Length)])
            : CreateMissing(path);

    /// <inheritdoc/>
    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken cancel) =>
        Task.FromResult(ReadBytes(path));

    /// <inheritdoc/>
    public Result WriteText(string path, string contents)
    {
        WriteBytes(path, _utf8.GetBytes(contents));

        return Result.Success();
    }

    /// <summary>
    /// Writes a file of bytes, such as compiled code, with no task to wait for.
    /// </summary>
    public void WriteBytes(string path, byte[] bytes)
    {
        string key = Normalize(path);
        ImmutableInterlocked.Update(ref _disk, disk => disk.Write(key, path, bytes));
    }

    /// <inheritdoc/>
    public Task<Result> WriteBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancel)
    {
        WriteBytes(path, bytes.ToArray());

        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc/>
    public Result Delete(string path, bool recursive = false)
    {
        string key = Normalize(path);
        Result deleted = Result.Success();
        ImmutableInterlocked.Update(
            ref _disk,
            disk =>
            {
                deleted = Result.Success();
                if (disk.Files.ContainsKey(key))
                    return disk with { Files = disk.Files.Remove(key) };

                string[] inside = [.. disk.Files.Keys.Where(file => IsUnder(file, key))];
                if (inside.Length > 0 && !recursive)
                {
                    deleted = Result.Failure($"{path} is not empty.");

                    return disk;
                }

                return disk with
                {
                    Files = disk.Files.RemoveRange(inside),
                    Folders = disk.Folders.Except(disk.Folders.Where(folder => folder == key || IsUnder(folder, key))),
                };
            }
        );

        return deleted;
    }

    /// <inheritdoc/>
    public Result Copy(string sourceFile, string destinationFile)
    {
        if (Find(sourceFile) is not { } source)
            return CreateMissing(sourceFile);

        WriteBytes(destinationFile, source.Bytes);

        return Result.Success();
    }

    private static Failure CreateMissing(string path) => Result.Failure($"{path} does not exist.");

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');

    private static string GetParent(string normalized)
    {
        int end = normalized.LastIndexOf('/', StringComparison.Ordinal);

        return end < 0 ? string.Empty : normalized[..end];
    }

    private static string GetName(string normalized) =>
        normalized[(normalized.LastIndexOf('/', StringComparison.Ordinal) + 1)..];

    private static bool IsUnder(string normalized, string folder) =>
        normalized.Length > folder.Length
        && normalized[folder.Length] == '/'
        && normalized.StartsWith(folder, StringComparison.Ordinal);

    // Whether name fits a pattern of the forms that Magic searches with: *, *.ext
    // or a whole name.
    private static bool Matches(string name, string pattern) =>
        pattern.StartsWith('*', StringComparison.Ordinal)
            ? name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
            : name.Equals(pattern, StringComparison.OrdinalIgnoreCase);

    private Result<string> ReadText(string path)
    {
        if (Find(path) is not { } entry)
            return CreateMissing(path);

        // A file that an editor wrote can start with a byte order mark, which is not text.
        ReadOnlySpan<byte> bytes = entry.Bytes;
        ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;

        return Result.Success(_utf8.GetString(bytes.StartsWith(mark) ? bytes[mark.Length..] : bytes));
    }

    private Entry? Find(string path) =>
        Volatile.Read(ref _disk).Files.TryGetValue(Normalize(path), out Entry entry) ? entry : null;

    // A file: its path as it was written, its bytes and the time of its last write.
    private readonly record struct Entry(string Path, byte[] Bytes, long Ticks);

    // The files and the created folders by their normalized paths, and how many writes there were.
    private sealed record Disk(
        ImmutableSortedDictionary<string, Entry> Files,
        ImmutableSortedSet<string> Folders,
        long Writes
    )
    {
        public bool HasFolder(string folder) =>
            Folders.Contains(folder)
            || Folders.Any(known => IsUnder(known, folder))
            || Files.Keys.Any(file => IsUnder(file, folder));

        // The disk after the next write, which gives the file at key its bytes and a newer time.
        public Disk Write(string key, string path, byte[] bytes)
        {
            long writes = Writes + 1;
            Entry entry = new(path, bytes, _firstWrite.Ticks + (writes * TimeSpan.TicksPerSecond));

            return this with
            {
                Files = Files.SetItem(key, entry),
                Writes = writes,
            };
        }
    }
}
