using System.Text.Json;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// The files with a sidecar under the asset directories: which of them are assets, what changed between two
/// indexes, and the version of what a file makes.
/// </summary>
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
        files.Write("Project/Notes/First.note", string.Empty);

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

    [Theory]
    [InlineData(new byte[] { 1, 2, 4 }, """{ "size": 1 }""", 1)]
    [InlineData(new byte[] { 1, 2, 3 }, """{ "size": 2 }""", 1)]
    [InlineData(new byte[] { 1, 2, 3 }, """{ "size": 1 }""", 2)]
    public void ComputeVersionChangesWithTheBytesTheSettingsAndTheImporter(byte[] bytes, string settings, int importer)
    {
        ulong before = AssetIndex.ComputeVersion([1, 2, 3], JsonElement.Parse("""{ "size": 1 }"""), 1);

        ulong now = AssetIndex.ComputeVersion(bytes, JsonElement.Parse(settings), importer);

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
        files.Write("First.note.meta", sidecar);

        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, "First.note.meta", "Tests/First.note", "First.note");

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadSidecarKeepsTheOtherKeysAsTheImportSettings()
    {
        MemoryFileSystem files = new();
        files.Write("First.note.meta", """{ "id": 4, "type": "Note", "size": 2 }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, "First.note.meta", "Tests/First.note", "First.note");

        Assert.Equal(2, read.Value?.Settings.GetProperty("size").GetInt32());
    }

    [Fact]
    public void ReadSidecarLeavesTheIdAndTheTypeOutOfTheImportSettings()
    {
        MemoryFileSystem files = new();
        files.Write("First.note.meta", """{ "id": 4, "type": "Note", "size": 2 }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, "First.note.meta", "Tests/First.note", "First.note");

        Assert.Equal(1, read.Value?.Settings.GetPropertyCount());
    }

    [Fact]
    public void ReadSidecarReadsTheTags()
    {
        MemoryFileSystem files = new();
        files.Write("First.note.meta", """{ "id": 4, "type": "Note", "tags": ["long", "old"] }""");

        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, "First.note.meta", "Tests/First.note", "First.note");

        Assert.Equal(["long", "old"], read.Value?.Tags);
    }

    /// <summary>
    /// Writes an empty file with a sidecar that gives it <paramref name="id"/> and <paramref name="type"/>.
    /// </summary>
    private static void Write(MemoryFileSystem files, string file, ulong id, string type)
    {
        files.Write(file, string.Empty);
        files.Write(file + IndexedFile.Sidecar, $$"""{ "id": {{id}}, "type": "{{type}}" }""");
    }

    /// <summary>
    /// The index of what <paramref name="directories"/> hold now.
    /// </summary>
    private static AssetIndex CreateIndex(MemoryFileSystem files, params AssetDirectory[] directories)
    {
        DirectoryListings listings = new(files);
        foreach (AssetDirectory directory in directories)
        {
            listings.Read(directory);
        }

        return AssetIndex.Create(listings, [.. directories], BuiltIn);
    }
}
