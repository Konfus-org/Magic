namespace Magic.Files;

/// <summary>
/// Where the folders that Core knows are, as full paths, and how a gem names a folder of its own.
/// </summary>
/// <remarks>
/// The host makes one for the process, and a part takes it in its constructor. What is Magic's own is beside its
/// executable. What is the user's own is under their local application data. A gem names its folder with
/// <see cref="RelativeToInstall"/> or <see cref="RelativeToUser"/>, so Core names no folder of a gem.
/// </remarks>
public sealed class Folders
{
    private readonly string _user;

    /// <param name="install">The folder of Magic's executable.</param>
    /// <param name="resources">The folder of Magic's own assets, or null when they are beside the executable.</param>
    /// <param name="user">The user's folder of Magic.</param>
    internal Folders(string install, string? resources, string user)
    {
        _user = user;
        Install = install;
        Resources = resources ?? RelativeToInstall("Resources");
        Gems = RelativeToInstall("Gems");
        Projects = RelativeToInstall("Projects");
        Crashes = RelativeToInstall("Crashes");
    }

    /// <summary>
    /// The folder of Magic's executable.
    /// </summary>
    public string Install { get; }

    /// <summary>
    /// Magic's own assets.
    /// </summary>
    /// <remarks>
    /// A development build reads them from the source tree, so that an edit there shows in the run.
    /// </remarks>
    public string Resources { get; }

    /// <summary>
    /// The built gems, each in a folder of its name.
    /// </summary>
    public string Gems { get; }

    /// <summary>
    /// The built code of the projects, each in a folder of its name.
    /// </summary>
    public string Projects { get; }

    /// <summary>
    /// The crash files, which <see cref="Debugging.Assert.Now"/> writes.
    /// </summary>
    public string Crashes { get; }

    /// <summary>
    /// The path that <paramref name="parts"/> make beside Magic's executable, as <c>RelativeToInstall("Logs")</c>.
    /// </summary>
    public string RelativeToInstall(params ReadOnlySpan<string> parts) => IFileSystem.Combine([Install, .. parts]);

    /// <summary>
    /// The path that <paramref name="parts"/> make in the user's folder of Magic.
    /// </summary>
    /// <remarks>
    /// Start with the name of a project for what is the user's own of that project, as
    /// <c>RelativeToUser(project.Name, "Saves")</c>.
    /// </remarks>
    public string RelativeToUser(params ReadOnlySpan<string> parts) => IFileSystem.Combine([_user, .. parts]);
}
