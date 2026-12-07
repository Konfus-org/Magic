using Magic.Projects;

namespace Magic.Files;

/// <summary>
/// Where what is the user's own is kept, under their local application data: a folder per project, with its
/// <c>Settings.json</c> and its <c>Saves</c>.
/// </summary>
public static class UserFolders
{
    /// <summary>
    /// <c>Magic</c> under the user's local application data: the folder of what is the user's own but not one
    /// project's.
    /// </summary>
    public static string GetAppFolder(IFileSystem files) =>
        files.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic");

    /// <summary>
    /// <c>Magic/&lt;project&gt;</c> under the user's local application data.
    /// </summary>
    public static string GetProjectFolder(IFileSystem files, Project project) =>
        files.Combine(GetAppFolder(files), project.Name);
}
