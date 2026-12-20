namespace Magic.Media.Pipeline;

/// <summary>
/// A folder that assets are found under, and the root that the paths of its assets start with.
/// </summary>
/// <remarks>
/// The root keeps the paths of two asset directories apart: Magic's built-in folder is <c>Magic</c>, a gem's is the
/// gem's name and a project's is the project's name. Its file <c>Shaders/Core/Heap.slang</c> has the asset path
/// <c>Magic/Shaders/Core/Heap.slang</c>.
/// </remarks>
/// <param name="Folder">The folder on disk, with no separator at its end.</param>
/// <param name="Root">The first folder of each asset path in it.</param>
internal sealed record AssetDirectory(string Folder, string Root)
{
    /// <summary>
    /// The asset path of <paramref name="file"/>, a file or folder under <see cref="Folder"/>: the root, then the path
    /// under the folder, with <c>/</c>.
    /// </summary>
    public string GetPath(string file) => $"{Root}/{file[(Folder.Length + 1)..].Replace('\\', '/')}";

    /// <summary>
    /// The file or folder on disk at asset path <paramref name="path"/>, or null when the path is not under the root.
    /// </summary>
    public string? FindFile(string path) =>
        path.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase) ? $"{Folder}/{path[(Root.Length + 1)..]}"
        : path.Equals(Root, StringComparison.OrdinalIgnoreCase) ? Folder
        : null;

    /// <summary>
    /// Whether <paramref name="file"/> is under <see cref="Folder"/>.
    /// </summary>
    /// <remarks>
    /// The separator is part of the comparison, so that an Assets2 folder does not count as an Assets one.
    /// </remarks>
    public bool Holds(string file) =>
        file.Replace('\\', '/').StartsWith(Folder.Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase);
}
