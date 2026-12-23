using System.IO;
using System.Linq;
using System.Text;
using Magic.Files;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A file system in memory, so that a test reads and writes no disk. Any thread.
/// </summary>
/// <remarks>
/// A folder exists when it was created or when a file is in it. The time of a write is a count of the writes, not the
/// clock, so each write gives its file a newer stamp. A path is the same with either separator.
/// </remarks>
public sealed class MemoryFileSystem : IFileSystem
{
    /// <summary>
    /// The time of the first write. Each later write is one second after the one before it.
    /// </summary>
    private static readonly DateTime _firstWrite = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _lock = new();

    private readonly Dictionary<string, Entry> _files = [with(StringComparer.Ordinal)];

    private readonly HashSet<string> _folders = [with(StringComparer.Ordinal)];

    private long _writes;

    /// <inheritdoc/>
    public bool FileExists(string path)
    {
        lock (_lock)
        {
            return _files.ContainsKey(Normalize(path));
        }
    }

    /// <inheritdoc/>
    public bool DirectoryExists(string path)
    {
        string folder = Normalize(path);
        lock (_lock)
        {
            return HasFolder(folder);
        }
    }

    /// <inheritdoc/>
    public Result<DateTime> GetLastWriteTime(string path) =>
        Find(path) is { } entry ? Result.Success(new DateTime(entry.Ticks, DateTimeKind.Utc)) : Missing(path);

    /// <inheritdoc/>
    public Result<(long Length, long Ticks)> GetStamp(string path) =>
        Find(path) is { } entry ? Result.Success(((long)entry.Bytes.Length, entry.Ticks)) : Missing(path);

    /// <inheritdoc/>
    public Result Touch(string path)
    {
        lock (_lock)
        {
            string key = Normalize(path);
            if (!_files.TryGetValue(key, out Entry entry))
                return Missing(path);

            _files[key] = entry with { Ticks = NextTicks() };
        }

        return Result.Success();
    }

    /// <inheritdoc/>
    public Result CreateDirectory(string path)
    {
        lock (_lock)
        {
            _folders.Add(Normalize(path));
        }

        return Result.Success();
    }

    /// <inheritdoc/>
    public Result<string[]> EnumerateFiles(string path, string searchPattern, bool recursive)
    {
        string folder = Normalize(path);
        lock (_lock)
        {
            if (!HasFolder(folder))
                return Missing(path);

            return Result.Success<string[]>([
                .. _files
                    .Where(file =>
                        IsUnder(file.Key, folder)
                        && (recursive || GetParent(file.Key) == folder)
                        && Matches(GetName(file.Key), searchPattern)
                    )
                    .Select(static file => file.Value.Path),
            ]);
        }
    }

    /// <inheritdoc/>
    public Result<string[]> EnumerateDirectories(string path)
    {
        string folder = Normalize(path);
        lock (_lock)
        {
            if (!HasFolder(folder))
                return Missing(path);

            // Each folder that was created, and each folder that a file is in, when it is one level under the path.
            IEnumerable<string> known = _folders.Concat(_files.Keys.Select(GetParent));
            HashSet<string> children = [with(StringComparer.Ordinal)];
            foreach (string under in known.Where(known => IsUnder(known, folder)))
            {
                int end = under.IndexOf('/', folder.Length + 1, StringComparison.Ordinal);
                children.Add(end < 0 ? under : under[..end]);
            }

            return Result.Success<string[]>([.. children.Select(child => IFileSystem.Combine(path, GetName(child)))]);
        }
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
    public Task<Result<string[]>> ReadLinesAsync(string path, CancellationToken cancel) =>
        Task.FromResult(ReadLines(path));

    /// <inheritdoc/>
    public Result<string> ReadText(string path)
    {
        if (Find(path) is not { } entry)
            return Missing(path);

        // A file that an editor wrote can start with a byte order mark, which is not text.
        ReadOnlySpan<byte> bytes = entry.Bytes;
        ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;

        return Result.Success(_utf8.GetString(bytes.StartsWith(mark) ? bytes[mark.Length..] : bytes));
    }

    /// <inheritdoc/>
    public Task<Result<string>> ReadTextAsync(string path, CancellationToken cancel) => Task.FromResult(ReadText(path));

    /// <inheritdoc/>
    public Result<byte[]> ReadBytes(string path) => ReadBytes(path, int.MaxValue);

    /// <inheritdoc/>
    public Result<byte[]> ReadBytes(string path, int count) =>
        Find(path) is { } entry ? Result.Success(entry.Bytes[..Math.Min(count, entry.Bytes.Length)]) : Missing(path);

    /// <inheritdoc/>
    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken cancel) =>
        Task.FromResult(ReadBytes(path));

    /// <inheritdoc/>
    public Result Write(string path, string contents)
    {
        Write(path, _utf8.GetBytes(contents));

        return Result.Success();
    }

    /// <summary>
    /// Writes a file of bytes, such as compiled code, with no task to wait for.
    /// </summary>
    public void Write(string path, byte[] bytes)
    {
        lock (_lock)
        {
            _files[Normalize(path)] = new Entry(path, bytes, NextTicks());
        }
    }

    /// <inheritdoc/>
    public Task<Result> WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancel)
    {
        Write(path, bytes.ToArray());

        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc/>
    public Result Delete(string path) => Delete(path, recursive: false);

    /// <inheritdoc/>
    public Result Delete(string path, bool recursive)
    {
        string key = Normalize(path);
        lock (_lock)
        {
            if (_files.Remove(key) || !HasFolder(key))
                return Result.Success();

            string[] inside = [.. _files.Keys.Where(file => IsUnder(file, key))];
            if (inside.Length > 0 && !recursive)
                return Result.Failure($"{path} is not empty.");

            foreach (string file in inside)
            {
                _files.Remove(file);
            }

            _folders.RemoveWhere(folder => folder == key || IsUnder(folder, key));
        }

        return Result.Success();
    }

    /// <inheritdoc/>
    public Result Copy(string sourceFile, string destinationFile)
    {
        if (Find(sourceFile) is not { } source)
            return Missing(sourceFile);

        Write(destinationFile, source.Bytes);

        return Result.Success();
    }

    private static Failure Missing(string path) => Result.Failure($"{path} does not exist.");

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

    /// <summary>
    /// Whether <paramref name="name"/> fits a pattern of the forms that Magic searches with: <c>*</c>, <c>*.ext</c>
    /// or a whole name.
    /// </summary>
    private static bool Matches(string name, string pattern) =>
        pattern.StartsWith('*', StringComparison.Ordinal)
            ? name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
            : name.Equals(pattern, StringComparison.OrdinalIgnoreCase);

    private Entry? Find(string path)
    {
        lock (_lock)
        {
            return _files.TryGetValue(Normalize(path), out Entry entry) ? entry : null;
        }
    }

    private bool HasFolder(string folder) =>
        _folders.Contains(folder)
        || _folders.Any(known => IsUnder(known, folder))
        || _files.Keys.Any(file => IsUnder(file, folder));

    private long NextTicks() => _firstWrite.Ticks + (++_writes * TimeSpan.TicksPerSecond);

    /// <summary>
    /// A file: its path as it was written, its bytes and the time of its last write.
    /// </summary>
    private readonly record struct Entry(string Path, byte[] Bytes, long Ticks);
}
