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
        files.Write(ProjectPath, """{ "name": "Game", "gems": ["First", "Second"] }""");

        Result<Project> read = Project.Read(files, ProjectPath);

        Assert.Equal(["First", "Second"], read.Value.Gems);
    }

    [Fact]
    public void ReadKeepsThePathOfTheFile()
    {
        MemoryFileSystem files = new();
        files.Write(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Result<Project> read = Project.Read(files, ProjectPath);

        Assert.Equal(ProjectPath, read.Value.Path);
    }

    [Fact]
    public void ReadFailsForAFileThatIsNotThere()
    {
        MemoryFileSystem files = new();

        Result<Project> read = Project.Read(files, ProjectPath);

        Assert.False(read.Ok);
    }

    [Theory]
    [InlineData("{ \"name\": ")]
    [InlineData("""{ "gems": [] }""")]
    [InlineData("""{ "name": "Game" }""")]
    public void ReadFailsForAFileThatIsNotAProject(string text)
    {
        MemoryFileSystem files = new();
        files.Write(ProjectPath, text);

        Result<Project> read = Project.Read(files, ProjectPath);

        Assert.False(read.Ok);
    }

    [Theory]
    [InlineData("Cache")]
    [InlineData("cache")]
    public void ReadFailsForAProjectWithTheNameOfTheCacheFolder(string name)
    {
        MemoryFileSystem files = new();
        files.Write(ProjectPath, $$"""{ "name": "{{name}}", "gems": [] }""");

        Result<Project> read = Project.Read(files, ProjectPath);

        Assert.False(read.Ok);
    }

    [Fact]
    public void TheCodeOfAProjectHasTheNameOfTheCodeProjectBesideItsFile()
    {
        MemoryFileSystem files = new();
        files.Write("Games/Game/Sources.csproj", string.Empty);
        string built = IFileSystem.Combine(Folders.Projects, "Sources", "Sources.dll");
        files.Write(built, string.Empty);
        Project project = new()
        {
            Name = "Game",
            Gems = [],
            Path = ProjectPath,
        };

        string? code = project.FindCodePath(files);

        Assert.Equal(built, code);
    }

    [Fact]
    public void AProjectWithNoCodeProjectBesideItsFileHasNoCode()
    {
        MemoryFileSystem files = new();
        files.Write(ProjectPath, string.Empty);
        Project project = new()
        {
            Name = "Game",
            Gems = [],
            Path = ProjectPath,
        };

        string? code = project.FindCodePath(files);

        Assert.Null(code);
    }

    [Fact]
    public void AProjectWithTwoCodeProjectsBesideItsFileHasNoCode()
    {
        MemoryFileSystem files = new();
        files.Write("Games/Game/Sources.csproj", string.Empty);
        files.Write("Games/Game/Tools.csproj", string.Empty);
        files.Write(IFileSystem.Combine(Folders.Projects, "Sources", "Sources.dll"), string.Empty);
        Project project = new()
        {
            Name = "Game",
            Gems = [],
            Path = ProjectPath,
        };

        string? code = project.FindCodePath(files);

        Assert.Null(code);
    }

    [Fact]
    public void AProjectWhoseCodeIsNotBuiltHasNoCode()
    {
        MemoryFileSystem files = new();
        files.Write("Games/Game/Sources.csproj", string.Empty);
        Project project = new()
        {
            Name = "Game",
            Gems = [],
            Path = ProjectPath,
        };

        string? code = project.FindCodePath(files);

        Assert.Null(code);
    }
}
