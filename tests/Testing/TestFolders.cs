using Magic.Files;

namespace Magic.Testing;

/// <summary>
/// The folders of a test, in a <see cref="MemoryFileSystem"/>.
/// </summary>
public static class TestFolders
{
    /// <summary>
    /// Folders with short names, which hold nothing: Magic's own in <c>Magic</c>, the user's in <c>User</c>.
    /// </summary>
    public static Folders Create() => new("Magic", null, "User");
}
