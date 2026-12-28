using System.Linq;
using System.Text.Json;
using Magic.Files;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// The index of the asset directories and of the files with a sidecar under them.
/// </summary>
/// <remarks>
/// The tests check which files are assets, where each is, what changed between two indexes, and the version of what a
/// file makes.
/// </remarks>
public sealed class AssetIndexTests
{
    private const string BuiltIn = "Built";

    [Fact]
    public void CreateFindsAFileWithASidecarByItsId()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/Notes/First.note", 4, "Note");

        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        Assert.Equal("Tests/Notes/First.note", index.ById[4].Path);
    }

    [Fact]
    public void CreateLeavesOutAFileWithNoSidecar()
    {
        MemoryFileSystem files = new();
        files.WriteText("Project/Notes/First.note", string.Empty);

        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        Assert.Empty(index.ByPath);
    }

    [Fact]
    public void CreateListsTheAssetsOfAFolder()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/Notes/First.note", 4, "Note");
        Write(files, "Project/Pages/First.page", 5, "Page");

        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        Assert.Equal(["Tests/Notes/First.note"], index.ByFolder["Tests/Notes"]);
    }

    [Fact]
    public void TheFirstDirectoryWinsAPathThatTwoDirectoriesHave()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/First.note", 4, "Note");
        Write(files, "Gem/First.note", 5, "Note");

        AssetIndex index = CreateIndex(
            files,
            new AssetDirectory("Project", "Tests"),
            new AssetDirectory("Gem", "Tests")
        );

        Assert.Equal(4UL, index.ByPath["Tests/First.note"].Id);
    }

    [Fact]
    public void AFileWithTheIdOfAFileAtAnotherPathIsNoAsset()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/First.note", 4, "Note");
        Write(files, "Project/Second.note", 4, "Note");

        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        Assert.Single(index.ByPath);
    }

    [Theory]
    [InlineData("Built/Notes/Default.note")]
    [InlineData("Built/Notes/Default/Default.note")]
    public void ABuiltInFileNamedDefaultIsTheDefaultOfItsType(string file)
    {
        MemoryFileSystem files = new();
        Write(files, file, 4, "Note");

        AssetIndex index = CreateIndex(files, new AssetDirectory(BuiltIn, "Magic"));

        Assert.Equal(4UL, index.Defaults["Note"].Id);
    }

    [Fact]
    public void AFileNamedDefaultOutsideTheBuiltInDirectoryIsNoDefault()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/Notes/Default.note", 4, "Note");

        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        Assert.Empty(index.Defaults);
    }

    [Fact]
    public void DiffGivesAnAssetWhoseFileIsGone()
    {
        MemoryFileSystem files = new();
        AssetDirectory directory = new("Project", "Tests");
        Write(files, "Project/First.note", 4, "Note");
        AssetIndex before = CreateIndex(files, directory);
        files.Delete("Project/First.note");
        files.Delete("Project/First.note.meta");
        AssetIndex now = CreateIndex(files, directory);

        HashSet<ulong> changed = AssetIndex.Diff(before, now, new HashSet<string>());

        Assert.Equal([4UL], changed);
    }

    [Fact]
    public void DiffGivesAnAssetThatIsNew()
    {
        MemoryFileSystem files = new();
        AssetDirectory directory = new("Project", "Tests");
        files.CreateDirectory(directory.Folder);
        AssetIndex before = CreateIndex(files, directory);
        Write(files, "Project/First.note", 4, "Note");
        AssetIndex now = CreateIndex(files, directory);

        HashSet<ulong> changed = AssetIndex.Diff(before, now, new HashSet<string>());

        Assert.Equal([4UL], changed);
    }

    [Fact]
    public void DiffGivesAnAssetWhoseFileWasTouched()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/First.note", 4, "Note");
        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        HashSet<ulong> changed = AssetIndex.Diff(index, index, new HashSet<string> { "Tests/First.note" });

        Assert.Equal([4UL], changed);
    }

    [Fact]
    public void DiffLeavesOutAnAssetThatDidNotChange()
    {
        MemoryFileSystem files = new();
        Write(files, "Project/First.note", 4, "Note");
        Write(files, "Project/Second.note", 5, "Note");
        AssetIndex index = CreateIndex(files, new AssetDirectory("Project", "Tests"));

        HashSet<ulong> changed = AssetIndex.Diff(index, index, new HashSet<string> { "Tests/First.note" });

        Assert.DoesNotContain(5UL, changed);
    }

    [Fact]
    public void ComputeVersionGivesOneVersionForTheSameFile()
    {
        JsonElement settings = JsonElement.Parse("""{ "size": 1 }""");

        ulong first = AssetIndex.ComputeVersion([1, 2, 3], settings, 1);

        ulong second = AssetIndex.ComputeVersion([1, 2, 3], settings, 1);

        Assert.Equal(first, second);
    }

    [Fact]
    public void ComputeVersionChangesWithTheBytes()
    {
        ulong before = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 1 }"""), 1);

        ulong now = AssetIndex.ComputeVersion([1, 2, 4], JsonElement.Parse("""{ "size": 1 }"""), 1);

        Assert.NotEqual(before, now);
    }

    [Fact]
    public void ComputeVersionChangesWithTheSettings()
    {
        ulong before = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 1 }"""), 1);

        ulong now = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 2 }"""), 1);

        Assert.NotEqual(before, now);
    }

    [Fact]
    public void ComputeVersionChangesWithTheImporter()
    {
        ulong before = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 1 }"""), 1);

        ulong now = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 1 }"""), 2);

        Assert.NotEqual(before, now);
    }

    [Theory]
    [InlineData("Magic/Materials/Default.mat", "Magic/Materials")]
    [InlineData("Default.mat", "")]
    public void GetFolderGivesTheFolderOfAPath(string path, string expected)
    {
        string folder = AssetIndex.GetFolder(path);

        Assert.Equal(expected, folder);
    }

    [Theory]
    [InlineData("""{ "type": "Note" }""")]
    [InlineData("""{ "id": 0, "type": "Note" }""")]
    [InlineData("""{ "id": "4", "type": "Note" }""")]
    [InlineData("""{ "id": 4 }""")]
    [InlineData("""{ "id": 4, "type": "" }""")]
    [InlineData("""{ "id": 4, "type": "Note", "tags": "one" }""")]
    [InlineData("not JSON")]
    public void ReadSidecarFailsForASidecarThatNamesNoAsset(string sidecar)
    {
        MemoryFileSystem files = new();
        files.WriteText("First.note.meta", sidecar);

        Result<IndexedFile> read = AssetIndex.ReadSidecar(
            files,
            JsonDialect.CreateCore(),
            "First.note.meta",
            "Tests/First.note",
            "First.note"
        );

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadSidecarKeepsTheOtherKeysAsTheImportSettings()
    {
        MemoryFileSystem files = new();
        files.WriteText("First.note.meta", """{ "id": 4, "type": "Note", "size": 2 }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(
            files,
            JsonDialect.CreateCore(),
            "First.note.meta",
            "Tests/First.note",
            "First.note"
        );

        Assert.Equal(2, read.Value?.Settings.GetProperty("size").GetInt32());
    }

    [Fact]
    public void ReadSidecarKeepsOnlyTheImportSettings()
    {
        MemoryFileSystem files = new();
        files.WriteText("First.note.meta", """{ "id": 4, "type": "Note", "size": 2 }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(
            files,
            JsonDialect.CreateCore(),
            "First.note.meta",
            "Tests/First.note",
            "First.note"
        );

        Assert.Equal(1, read.Value?.Settings.GetPropertyCount());
    }

    [Fact]
    public void ReadSidecarReadsTheTags()
    {
        MemoryFileSystem files = new();
        files.WriteText("First.note.meta", """{ "id": 4, "type": "Note", "tags": ["long", "old"] }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(
            files,
            JsonDialect.CreateCore(),
            "First.note.meta",
            "Tests/First.note",
            "First.note"
        );

        Assert.Equal(["long", "old"], read.Value?.Tags);
    }

    [Fact]
    public void FindDirectoryGivesTheLongestDirectoryThatHoldsTheFile()
    {
        AssetDirectory project = new("Project", "Tests");
        AssetDirectory gem = new("Project/Gems/Lamp", "Lamp");
        AssetIndex index = AssetIndex.Create([project, gem], BuiltIn, new Log(new FakeTime()));

        AssetDirectory? found = index.FindDirectory("Project/Gems/Lamp/Shade.note");

        Assert.Same(gem, found);
    }

    [Fact]
    public void FindDirectoryGivesNullForAFileThatNoDirectoryHolds()
    {
        AssetIndex index = AssetIndex.Create(
            [new AssetDirectory("Project", "Tests")],
            BuiltIn,
            new Log(new FakeTime())
        );

        AssetDirectory? found = index.FindDirectory("Elsewhere/First.note");

        Assert.Null(found);
    }

    [Fact]
    public void GetAssetPathGivesThePathUnderTheRootOfTheDirectory()
    {
        AssetIndex index = AssetIndex.Create(
            [new AssetDirectory("Project", "Tests")],
            BuiltIn,
            new Log(new FakeTime())
        );

        string path = index.GetAssetPath("Project/Notes/First.note");

        Assert.Equal("Tests/Notes/First.note", path);
    }

    [Fact]
    public void GetAssetPathGivesTheNameOfAFileThatNoDirectoryHolds()
    {
        AssetIndex index = AssetIndex.Create(
            [new AssetDirectory("Project", "Tests")],
            BuiltIn,
            new Log(new FakeTime())
        );

        string path = index.GetAssetPath("Elsewhere/First.note");

        Assert.Equal("First.note", path);
    }

    [Fact]
    public void FindNextIdGivesTheIdAfterTheHighestOfTheDirectory()
    {
        AssetIndex index = CreateIndexOfNotes(("Project/First.note", 4), ("Project/Second.note", 9));

        Result<ulong> next = index.FindNextId("Project/Third.note");

        Assert.Equal(10UL, next.Value);
    }

    [Fact]
    public void FindNextIdSkipsAnIdThatAFileOfAnotherDirectoryHas()
    {
        AssetIndex index = CreateIndexOfNotes(("Project/First.note", 4), ("Other/Second.note", 5));

        Result<ulong> next = index.FindNextId("Project/Third.note");

        Assert.Equal(6UL, next.Value);
    }

    [Fact]
    public void FindNextIdFailsForAFileThatNoDirectoryHolds()
    {
        AssetIndex index = CreateIndexOfNotes(("Project/First.note", 4));

        Result<ulong> next = index.FindNextId("Elsewhere/Third.note");

        Assert.False(next.Ok);
    }

    [Fact]
    public void FindFileGivesTheFileOfAnId()
    {
        AssetIndex index = CreateIndexOfNotes(("Project/First.note", 4));

        IndexedFile? file = index.FindFile(4);

        Assert.Equal("Tests/First.note", file?.Path);
    }

    [Fact]
    public void FindFileGivesNullForAnIdThatNoFileHas()
    {
        AssetIndex index = CreateIndexOfNotes(("Project/First.note", 4));

        IndexedFile? file = index.FindFile(5);

        Assert.Null(file);
    }

    // The index of the directories Project, with the root Tests, and Other, with each of
    // notes in it.
    private static AssetIndex CreateIndexOfNotes(params (string File, ulong Id)[] notes)
    {
        MemoryFileSystem files = new();
        AssetDirectory project = new("Project", "Tests");
        AssetDirectory other = new("Other", "Others");
        files.CreateDirectory(project.Folder);
        files.CreateDirectory(other.Folder);
        foreach ((string file, ulong id) in notes)
        {
            Write(files, file, id, "Note");
        }

        return CreateIndex(files, project, other);
    }

    // Writes an empty file with a sidecar that gives it id and type.
    private static void Write(MemoryFileSystem files, string file, ulong id, string type)
    {
        files.WriteText(file, string.Empty);
        files.WriteText(file + IndexedFile.Sidecar, $$"""{ "id": {{id}}, "type": "{{type}}" }""");
    }

    // The index of what directories hold now.
    private static AssetIndex CreateIndex(MemoryFileSystem files, params AssetDirectory[] directories)
    {
        JsonDialect json = JsonDialect.CreateCore();
        Log log = new(new FakeTime());

        return AssetIndex.Create([.. directories.Select(directory => directory.Read(files, json, log))], BuiltIn, log);
    }
}
