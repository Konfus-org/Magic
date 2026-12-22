using System.Diagnostics;
using System.Globalization;
using Magic.Projects;

namespace Magic.Files;

/// <summary>
/// Where each folder of Magic is, as a full path. No other code builds the path of one of these folders.
/// </summary>
/// <remarks>
/// What is Magic's own is beside its executable. What is the user's own is under their local application data, with a
/// folder for each project.
/// </remarks>
public static class Folders
{
    /// <summary>
    /// The time at the start of the name of a log file or a crash file, so that the names sort by age.
    /// </summary>
    internal const string TimeFormat = "yyyy-MM-dd_HH-mm-ss.fff";

    /// <summary>
    /// The folder of Magic's executable.
    /// </summary>
    public static string Install { get; } = AppContext.BaseDirectory;

    /// <summary>
    /// Magic's own assets. A development build reads them from the source tree, so that an edit there shows in the
    /// run.
    /// </summary>
    public static string Resources { get; } =
        BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : IFileSystem.Combine(Install, "Resources");

    /// <summary>
    /// The built gems, each in a folder of its name.
    /// </summary>
    public static string Gems { get; } = IFileSystem.Combine(Install, "Gems");

    /// <summary>
    /// The built code of the projects, each in a folder of its name.
    /// </summary>
    public static string Projects { get; } = IFileSystem.Combine(Install, "Projects");

    /// <summary>
    /// The log files and the crash files.
    /// </summary>
    public static string Logs { get; } = IFileSystem.Combine(Install, "Logs");

    /// <summary>
    /// The log file of this process, which exists when the project lists a gem that writes it.
    /// </summary>
    /// <remarks>
    /// The start of the process and its id name the file, so that each run of the process writes on in it, the names
    /// sort by age, and two processes that start together stay apart.
    /// </remarks>
    public static string LogFile { get; } = IFileSystem.Combine(Logs, NameLogFile());

    public static string Screenshots { get; } = IFileSystem.Combine(Install, "Screenshots");

    /// <summary>
    /// The frame captures of a graphics debugger.
    /// </summary>
    public static string Captures { get; } = IFileSystem.Combine(Install, "Captures");

    /// <summary>
    /// What is the user's own but not one project's.
    /// </summary>
    public static string User { get; } =
        IFileSystem.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic");

    public static string BugReports { get; } = IFileSystem.Combine(User, "Bug Reports");

    /// <summary>
    /// What this machine built from the assets of the projects, each in a folder of its name.
    /// </summary>
    public static string Caches { get; } = IFileSystem.Combine(User, "Cache");

    /// <summary>
    /// What is the user's own of <paramref name="project"/>, such as its settings.
    /// </summary>
    public static string GetUserProject(Project project) => IFileSystem.Combine(User, project.Name);

    public static string GetSaves(Project project) => IFileSystem.Combine(GetUserProject(project), "Saves");

    /// <summary>
    /// What this machine built from the assets of <paramref name="project"/>.
    /// </summary>
    public static string GetCache(Project project) => IFileSystem.Combine(Caches, project.Name);

    private static string NameLogFile()
    {
        using Process self = Process.GetCurrentProcess();

        string started = self.StartTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

        return $"{started}_{Environment.ProcessId}.log";
    }
}
