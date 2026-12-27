using Magic.Files;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// A project: what its <c>.magic</c> file says, and where its built code is.
/// </summary>
public sealed class ProjectTests
{
    private const string ProjectPath = "Games/Game/Game.magic";

    [Fact]
    public void ReadGivesTheGemsThatTheFileLists()
    {
        MemoryFileSystem files = new();
        files.WriteText(ProjectPath, """{ "name": "Game", "gems": ["First", "Second"] }""");

        Result<Project> read = Project.Read(files, JsonDialect.CreateCore(), ProjectPath);

        Assert.Equal(["First", "Second"], read.Value.Gems);
    }

    [Fact]
    public void ReadKeepsThePathOfTheFile()
    {
        MemoryFileSystem files = new();
        files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Result<Project> read = Project.Read(files, JsonDialect.CreateCore(), ProjectPath);

        Assert.Equal(ProjectPath, read.Value.Path);
    }

    [Fact]
    public void ReadFailsForAFileThatIsNotThere()
    {
        MemoryFileSystem files = new();

        Result<Project> read = Project.Read(files, JsonDialect.CreateCore(), ProjectPath);

        Assert.False(read.Ok);
    }

    [Theory]
    [InlineData("{ \"name\": ")]
    [InlineData("""{ "gems": [] }""")]
    [InlineData("""{ "name": "Game" }""")]
    public void ReadFailsForAFileThatIsNotAProject(string text)
    {
        MemoryFileSystem files = new();
        files.WriteText(ProjectPath, text);

        Result<Project> read = Project.Read(files, JsonDialect.CreateCore(), ProjectPath);

        Assert.False(read.Ok);
    }

    [Theory]
    [InlineData("Cache")]
    [InlineData("cache")]
    public void ReadFailsForAProjectWithTheNameOfTheCacheFolder(string name)
    {
        MemoryFileSystem files = new();
        files.WriteText(ProjectPath, $$"""{ "name": "{{name}}", "gems": [] }""");

        Result<Project> read = Project.Read(files, JsonDialect.CreateCore(), ProjectPath);

        Assert.False(read.Ok);
    }

    [Fact]
    public void TheCodeOfAProjectHasTheNameOfTheCodeProjectBesideItsFile()
    {
        MemoryFileSystem files = new();
        Folders folders = TestFolders.Create();
        files.WriteText("Games/Game/Sources.csproj", string.Empty);
        string built = IFileSystem.Combine(folders.Projects, "Sources", "Sources.dll");
        files.WriteText(built, string.Empty);
        Project project = CreateProject();

        string? code = project.FindCodePath(files, folders);

        Assert.Equal(built, code);
    }

    [Fact]
    public void AProjectWithNoCodeProjectBesideItsFileHasNoCode()
    {
        MemoryFileSystem files = new();
        Folders folders = TestFolders.Create();
        files.WriteText(ProjectPath, string.Empty);
        Project project = CreateProject();

        string? code = project.FindCodePath(files, folders);

        Assert.Null(code);
    }

    [Fact]
    public void AProjectWithTwoCodeProjectsBesideItsFileHasNoCode()
    {
        MemoryFileSystem files = new();
        Folders folders = TestFolders.Create();
        files.WriteText("Games/Game/Sources.csproj", string.Empty);
        files.WriteText("Games/Game/Tools.csproj", string.Empty);
        files.WriteText(IFileSystem.Combine(folders.Projects, "Sources", "Sources.dll"), string.Empty);
        Project project = CreateProject();

        string? code = project.FindCodePath(files, folders);

        Assert.Null(code);
    }

    [Fact]
    public void AProjectWhoseCodeIsNotBuiltHasNoCode()
    {
        MemoryFileSystem files = new();
        Folders folders = TestFolders.Create();
        files.WriteText("Games/Game/Sources.csproj", string.Empty);
        Project project = CreateProject();

        string? code = project.FindCodePath(files, folders);

        Assert.Null(code);
    }

    private static Project CreateProject() =>
        new()
        {
            Name = "Game",
            Gems = [],
            Path = ProjectPath,
        };
}
