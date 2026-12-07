using System.Diagnostics.CodeAnalysis;
using System.IO;
using Magic.Utils;

namespace Magic.Files;

/// <summary>
/// The disk, as the one way the engine and its gems reach it. Work the disk can refuse returns a
/// <see cref="Result"/> with the reason.
/// </summary>
public interface IFileSystem
{
    [SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The one way to build a path.")]
    static string Combine(params ReadOnlySpan<string> parts) => Path.Combine(parts);

    /// <summary>
    /// The folder that holds <paramref name="path"/>, or empty for a root.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The one way to take a path apart.")]
    static string GetParent(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    bool FileExists(string path);
    bool DirectoryExists(string path);

    /// <summary>
    /// When the file at <paramref name="path"/> was last written, in UTC.
    /// </summary>
    Result<DateTime> GetLastWriteTime(string path);

    /// <summary>
    /// The size in bytes and the last write time, in UTC ticks, of the file at <paramref name="path"/>: what changes
    /// when its contents do.
    /// </summary>
    Result<(long Length, long Ticks)> GetStamp(string path);

    Result Touch(string path);

    Result CreateDirectory(string path);
    Result<string[]> EnumerateFiles(string path, string searchPattern, bool recursive);
    Result<string[]> EnumerateDirectories(string path);
    Result<string[]> ReadLines(string path);

    Task<Result<string[]>> ReadLinesAsync(string path, CancellationToken cancel);

    Result<string> ReadText(string path);

    Task<Result<string>> ReadTextAsync(string path, CancellationToken cancel);

    Result<byte[]> ReadBytes(string path);

    /// <summary>
    /// The first <paramref name="count"/> bytes of the file at <paramref name="path"/>, or all of them when the file
    /// is shorter.
    /// </summary>
    Result<byte[]> ReadBytes(string path, int count);

    Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken cancel);

    Result Write(string path, string contents);

    /// <summary>
    /// Writes <paramref name="bytes"/> as the whole file at <paramref name="path"/>, and makes its folders.
    /// </summary>
    /// <remarks>
    /// It writes beside the file and moves the result over the file, so a reader, or a crash, finds the whole file: as
    /// it was or as it is now.
    /// </remarks>
    Task<Result> WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancel);

    /// <summary>
    /// Deletes the file or empty folder at <paramref name="path"/>; nothing happens when there is none.
    /// </summary>
    Result Delete(string path);

    /// <summary>
    /// Deletes the file or folder at <paramref name="path"/>; nothing happens when there is none.
    /// </summary>
    /// <remarks>
    /// <paramref name="recursive"/> applies only to a folder: it also deletes everything in it. Without it, a folder
    /// that is not empty is refused.
    /// </remarks>
    Result Delete(string path, bool recursive);

    Result Copy(string sourceFile, string destinationFile);

    /// <summary>
    /// Watches the directory tree under <paramref name="path"/> and calls <paramref name="touched"/> with the full path
    /// of each changed file that matches <paramref name="filter"/>, until the watch is disposed.
    /// </summary>
    /// <remarks>
    /// A change is a file that is made, written, deleted or renamed; a rename calls it with the old path and the new
    /// one. <paramref name="touched"/> runs on a background thread.
    /// </remarks>
    Result<IDisposable> Watch(string path, string filter, Action<string> touched);
}
