using Magic.Files;

namespace Magic.Development;

/// <summary>
/// Where a development build runs: the real clock, disk and console.
/// </summary>
internal static class DevContext
{
    // A player runs a Release build.
#if RELEASE
    private static bool IsDebug => false;
#else
    private static bool IsDebug => true;

    public static AppContext Create()
    {
        FileSystem files = new();
        Folders folders = new(
            System.AppContext.BaseDirectory,
            BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : null,
            IFileSystem.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic")
        );

        return new AppContext(
            TimeProvider.System,
            files,
            folders,
            new GemLoader(files, folders),
            Terminal: null,
            IsDebug
        );
    }
#endif
}
