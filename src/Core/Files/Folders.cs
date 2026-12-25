namespace Magic.Files;

/// <summary>
/// Where the folders that Core knows are, as full paths, and how a gem names a folder of its own.
/// </summary>
/// <remarks>
/// What is Magic's own is beside its executable. What is the user's own is under their local application data. A gem
/// names its folder with <see cref="RelativeToInstall"/> or <see cref="RelativeToUser"/>, so Core names no folder of a
/// gem.
/// </remarks>
public static class Folders
{
    private static readonly string _user = IFileSystem.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Magic"
    );

    /// <summary>
    /// The folder of Magic's executable.
    /// </summary>
    public static string Install { get; } = AppContext.BaseDirectory;

    /// <summary>
    /// Magic's own assets.
    /// </summary>
    /// <remarks>
    /// A development build reads them from the source tree, so that an edit there shows in the run.
    /// </remarks>
    public static string Resources { get; } =
        BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : RelativeToInstall("Resources");

    /// <summary>
    /// The built gems, each in a folder of its name.
    /// </summary>
    public static string Gems { get; } = RelativeToInstall("Gems");

    /// <summary>
    /// The built code of the projects, each in a folder of its name.
    /// </summary>
    public static string Projects { get; } = RelativeToInstall("Projects");

    /// <summary>
    /// The crash files, which <see cref="Debugging.Assert.Now"/> writes.
    /// </summary>
    public static string Crashes { get; } = RelativeToInstall("Crashes");

    /// <summary>
    /// The path that <paramref name="parts"/> make beside Magic's executable, as <c>RelativeToInstall("Logs")</c>.
    /// </summary>
    public static string RelativeToInstall(params ReadOnlySpan<string> parts) =>
        IFileSystem.Combine([Install, .. parts]);

    /// <summary>
    /// The path that <paramref name="parts"/> make in the user's folder of Magic.
    /// </summary>
    /// <remarks>
    /// Start with the name of a project for what is the user's own of that project, as
    /// <c>RelativeToUser(project.Name, "Saves")</c>.
    /// </remarks>
    public static string RelativeToUser(params ReadOnlySpan<string> parts) => IFileSystem.Combine([_user, .. parts]);
}
