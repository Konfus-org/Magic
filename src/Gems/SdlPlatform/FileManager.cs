using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Magic.Debugging;

namespace Magic.SdlPlatform;

/// <summary>
/// Shows a file in the OS's file manager: selected in Explorer on Windows and in Finder on macOS, and its folder
/// through <c>xdg-open</c> on Linux.
/// </summary>
/// <remarks>
/// A process that a packaged Windows app starts, such as Magic started from an MSIX app, writes under the user's
/// local application data into the package's own store, and Explorer runs outside the package and does not see that
/// store. So on Windows the path that Explorer gets is the one that the file system gives for an open handle to the
/// file (<c>GetFinalPathNameByHandleW</c>), which is the real place of the file in both cases.
/// </remarks>
internal static unsafe partial class FileManager
{
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;

    private const uint OpenExisting = 3;

    private const uint FileFlagBackupSemantics = 0x02000000;

    private const nint InvalidHandle = -1;

    /// <summary>
    /// The prefix of a path that <c>GetFinalPathNameByHandleW</c> gives, as <c>\\?\C:\...</c>.
    /// </summary>
    private const string LongPathPrefix = @"\\?\";

    /// <summary>
    /// Shows <paramref name="file"/> in the file manager; a warning when the file manager does not start.
    /// </summary>
    public static void Show(string file, string folder)
    {
        // Explorer reads its own command line: the path goes in quotes after "/select,", not as an argument quoted
        // whole, which is how ArgumentList would quote it.
        ProcessStartInfo start =
            OperatingSystem.IsWindows()
                ? new ProcessStartInfo("explorer") { Arguments = $"/select,\"{GetFinalPath(file)}\"" }
            : OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", ["-R", file])
            : new ProcessStartInfo("xdg-open", [folder]);
        start.UseShellExecute = false;
        try
        {
            using Process? opened = Process.Start(start);
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"The file manager did not show {file} through {start.FileName}: {ex.Message}");
        }
    }

    /// <summary>
    /// The path that the file system gives for an open handle to <paramref name="path"/>, on Windows;
    /// <paramref name="path"/> itself when it can not be opened.
    /// </summary>
    private static string GetFinalPath(string path)
    {
        nint handle = CreateFileW(path, 0, FileShareAll, 0, OpenExisting, FileFlagBackupSemantics, 0);
        if (handle == InvalidHandle)
            return path;

        try
        {
            char* buffer = stackalloc char[1024];
            uint length = GetFinalPathNameByHandleW(handle, buffer, 1024, 0);
            if (length is 0 or >= 1024)
                return path;

            string final = new(buffer, 0, (int)length);

            return final.StartsWith(LongPathPrefix, StringComparison.Ordinal) ? final[LongPathPrefix.Length..] : final;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateFileW(
        string fileName,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template
    );

    [LibraryImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetFinalPathNameByHandleW(nint file, char* path, uint length, uint flags);

    [LibraryImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
