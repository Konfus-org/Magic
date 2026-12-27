using System.Diagnostics.CodeAnalysis;
using System.IO;
using Magic.Utils;

namespace Magic.Files;

/// <summary>
/// The disk, as the one way the engine and its gems reach it.
/// </summary>
/// <remarks>
/// Work the disk can refuse returns a <see cref="Result"/> with the reason.
/// </remarks>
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
    /// The size in bytes and the last write time, in UTC ticks, of the file at <paramref name="path"/>: what changes
    /// when its contents do.
    /// </summary>
    Result<(long Length, long Ticks)> ReadStamp(string path);

    Result Touch(string path);

    Result CreateDirectory(string path);
    Result<string[]> EnumerateFiles(string path, string searchPattern, bool recursive);
    Result<string[]> EnumerateDirectories(string path);
    Result<string[]> ReadLines(string path);

    Result<byte[]> ReadBytes(string path);

    /// <summary>
    /// The first <paramref name="count"/> bytes of the file at <paramref name="path"/>, or all of them when the file
    /// is shorter.
    /// </summary>
    Result<byte[]> ReadBytes(string path, int count);

    Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken cancel);

    Result WriteText(string path, string contents);

    /// <summary>
    /// Writes <paramref name="bytes"/> as the whole file at <paramref name="path"/>, and makes its folders.
    /// </summary>
    /// <remarks>
    /// It writes beside the file and moves the result over the file, so a reader, or a crash, finds the whole file: as
    /// it was or as it is now.
    /// </remarks>
    Task<Result> WriteBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancel);

    /// <summary>
    /// Deletes the file or folder at <paramref name="path"/>; nothing happens when there is none.
    /// </summary>
    /// <remarks>
    /// <paramref name="recursive"/> applies only to a folder: it also deletes everything in it. Without it, a folder
    /// that is not empty is refused.
    /// </remarks>
    Result Delete(string path, bool recursive = false);

    Result Copy(string sourceFile, string destinationFile);
}
