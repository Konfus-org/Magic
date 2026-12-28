using System.Diagnostics.CodeAnalysis;
using System.IO;
using Magic.Utils;
using Microsoft.Win32.SafeHandles;

namespace Magic.Files;

/// <summary>
/// The <see cref="IFileSystem"/> that reaches the real disk.
/// </summary>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The IFileSystem implementation is the one place that touches the disk."
)]
internal sealed class FileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    // System.IO gives 1601 for a missing file, not an error.
    public Result<(long Length, long Ticks)> ReadStamp(string path) =>
        Run<(long Length, long Ticks)>(() =>
        {
            FileInfo info = new(path);
            if (!info.Exists)
                return Result.Failure($"{path} does not exist.");

            return Result.Success((info.Length, info.LastWriteTimeUtc.Ticks));
        });

    public Result Touch(string path) => Run(() => File.SetLastWriteTimeUtc(path, DateTime.UtcNow));

    public Result CreateDirectory(string path) =>
        Run(() =>
        {
            _ = Directory.CreateDirectory(path);
        });

    public Result<string[]> EnumerateFiles(string path, string searchPattern, bool recursive) =>
        Run(() =>
            Result.Success(
                Directory.GetFiles(
                    path,
                    searchPattern,
                    recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly
                )
            )
        );

    public Result<string[]> EnumerateDirectories(string path) =>
        Run(() => Result.Success(Directory.GetDirectories(path)));

    public Result<string[]> ReadLines(string path) => Run(() => Result.Success(File.ReadAllLines(path)));

    public Result<byte[]> ReadBytes(string path) => ReadBytes(path, Array.MaxLength);

    public Result<byte[]> ReadBytes(string path, int count) =>
        Run<byte[]>(() =>
        {
            using SafeFileHandle handle = OpenForRead(path, FileOptions.None);
            Result<int> length = ReadLength(handle);
            if (!length.Ok)
                return Result.Failure(length.Error);

            byte[] bytes = new byte[Math.Min(count, length.Value)];
            int read = 0;
            while (read < bytes.Length)
            {
                int readNow = RandomAccess.Read(handle, bytes.AsSpan(read), read);
                if (readNow == 0)
                    break;

                read += readNow;
            }

            return Result.Success(read == bytes.Length ? bytes : bytes[..read]);
        });

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken cancel) =>
        RunAsync<byte[]>(async () =>
        {
            using SafeFileHandle handle = OpenForRead(path, FileOptions.Asynchronous);
            Result<int> length = ReadLength(handle);
            if (!length.Ok)
                return Result.Failure(length.Error);

            byte[] bytes = new byte[length.Value];
            int read = 0;
            while (read < bytes.Length)
            {
                int readNow = await RandomAccess
                    .ReadAsync(handle, bytes.AsMemory(read), read, cancel)
                    .ConfigureAwait(false);
                if (readNow == 0)
                    break;

                read += readNow;
            }

            return Result.Success(read == bytes.Length ? bytes : bytes[..read]);
        });

    public Result WriteText(string path, string contents) => Run(() => File.WriteAllText(path, contents));

    public async Task<Result> WriteBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancel)
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (IFileSystem.GetParent(path) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);

            await File.WriteAllBytesAsync(temporary, bytes, cancel).ConfigureAwait(false);
            Replace(temporary, path);

            return Result.Success();
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            return Result.Failure(ex.Message);
        }
        finally
        {
            // Left behind only when the write failed or was canceled.
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public Result Delete(string path, bool recursive = false) =>
        Run(() =>
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive);
            else
                File.Delete(path);
        });

    public Result Copy(string sourceFile, string destinationFile) =>
        Run(() => File.Copy(sourceFile, destinationFile, overwrite: true));

    public Result<Stream> OpenForAppend(string path) =>
        Run(() => Result.Success<Stream>(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)));

    public Result<Subscription> Watch(string folder, Action<string> changed) =>
        Run(() =>
        {
            FileSystemWatcher watch = new(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            watch.Created += (_, change) => changed(change.FullPath);
            watch.Changed += (_, change) => changed(change.FullPath);
            watch.Deleted += (_, change) => changed(change.FullPath);
            watch.Renamed += (_, change) =>
            {
                changed(change.OldFullPath);
                changed(change.FullPath);
            };
            try
            {
                watch.EnableRaisingEvents = true;
            }
            catch
            {
                watch.Dispose();

                throw;
            }

            return Result.Success(new Subscription(watch.Dispose));
        });

    // Returns the reason when the disk refuses the work. Anything else that it throws is a bug and goes on.
    private static Result<T> Run<T>(Func<Result<T>> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            return Result.Failure(ex.Message);
        }
    }

    private static Result Run(Action work)
    {
        try
        {
            work();

            return Result.Success();
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            return Result.Failure(ex.Message);
        }
    }

    private static async Task<Result<T>> RunAsync<T>(Func<Task<Result<T>>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            return Result.Failure(ex.Message);
        }
    }

    // What the disk throws for a path that is missing, locked, malformed or not allowed.
    private static bool IsRefusal(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    // Shares delete, so that Replace can work during the read, and write, to read a file that is still written.
    private static SafeFileHandle OpenForRead(string path, FileOptions options) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, options);

    // The size of the file, or why one array cannot hold it.
    private static Result<int> ReadLength(SafeFileHandle handle)
    {
        long length = RandomAccess.GetLength(handle);
        if (length > Array.MaxLength)
        {
            return Result.Failure(
                $"the file is {length} bytes, more than the {Array.MaxLength} bytes that one array holds."
            );
        }

        return Result.Success((int)length);
    }

    // On Windows, a move fails while a reader holds the file, but File.Replace works. A move makes the first file.
    private static void Replace(string from, string to)
    {
        try
        {
            File.Replace(from, to, destinationBackupFileName: null);
        }
        catch (FileNotFoundException) when (File.Exists(from))
        {
            File.Move(from, to, overwrite: true);
        }
    }
}
