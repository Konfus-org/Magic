using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// What assets there are at one moment: the asset directories and the files that they hold.
/// </summary>
public sealed class AssetDatabaseTests
{
    [Fact]
    public void FindDirectoryGivesTheLongestDirectoryThatHoldsTheFile()
    {
        AssetDirectory project = new("Project", "Tests");
        AssetDirectory gem = new("Project/Gems/Lamp", "Lamp");
        AssetDatabase database = new() { Directories = [project, gem] };

        AssetDirectory? found = database.FindDirectory("Project/Gems/Lamp/Shade.note");

        Assert.Same(gem, found);
    }

    [Fact]
    public void FindDirectoryGivesNullForAFileThatNoDirectoryHolds()
    {
        AssetDatabase database = new() { Directories = [new AssetDirectory("Project", "Tests")] };

        AssetDirectory? found = database.FindDirectory("Elsewhere/First.note");

        Assert.Null(found);
    }

    [Fact]
    public void GetAssetPathGivesThePathUnderTheRootOfTheDirectory()
    {
        AssetDatabase database = new() { Directories = [new AssetDirectory("Project", "Tests")] };

        string path = database.GetAssetPath("Project/Notes/First.note");

        Assert.Equal("Tests/Notes/First.note", path);
    }

    [Fact]
    public void GetAssetPathGivesTheNameOfAFileThatNoDirectoryHolds()
    {
        AssetDatabase database = new() { Directories = [new AssetDirectory("Project", "Tests")] };

        string path = database.GetAssetPath("Elsewhere/First.note");

        Assert.Equal("First.note", path);
    }

    [Fact]
    public void GetNextIdGivesTheIdAfterTheHighestOfTheDirectory()
    {
        AssetDatabase database = CreateDatabase(("Project/First.note", 4), ("Project/Second.note", 9));

        Result<ulong> next = database.GetNextId("Project/Third.note");

        Assert.Equal(10UL, next.Value);
    }

    [Fact]
    public void GetNextIdSkipsAnIdThatAFileOfAnotherDirectoryHas()
    {
        AssetDatabase database = CreateDatabase(("Project/First.note", 4), ("Other/Second.note", 5));

        Result<ulong> next = database.GetNextId("Project/Third.note");

        Assert.Equal(6UL, next.Value);
    }

    [Fact]
    public void GetNextIdFailsForAFileThatNoDirectoryHolds()
    {
        AssetDatabase database = CreateDatabase(("Project/First.note", 4));

        Result<ulong> next = database.GetNextId("Elsewhere/Third.note");

        Assert.False(next.Ok);
    }

    [Fact]
    public void FindFileGivesTheFileOfAnId()
    {
        AssetDatabase database = CreateDatabase(("Project/First.note", 4));

        IndexedFile? file = database.FindFile(4);

        Assert.Equal("Tests/First.note", file?.Path);
    }

    [Fact]
    public void FindFileGivesNullForAnIdThatNoFileHas()
    {
        AssetDatabase database = CreateDatabase(("Project/First.note", 4));

        IndexedFile? file = database.FindFile(5);

        Assert.Null(file);
    }

    /// <summary>
    /// A database over the directories <c>Project</c>, with the root <c>Tests</c>, and <c>Other</c>, with each of
    /// <paramref name="notes"/> in it.
    /// </summary>
    private static AssetDatabase CreateDatabase(params (string File, ulong Id)[] notes)
    {
        MemoryFileSystem files = new();
        AssetDirectory project = new("Project", "Tests");
        AssetDirectory other = new("Other", "Others");
        files.CreateDirectory(project.Folder);
        files.CreateDirectory(other.Folder);
        foreach ((string file, ulong id) in notes)
        {
            files.Write(file, string.Empty);
            files.Write(file + IndexedFile.Sidecar, $$"""{ "id": {{id}}, "type": "Note" }""");
        }

        DirectoryListings listings = new(files);
        listings.Read(project);
        listings.Read(other);

        return new AssetDatabase
        {
            Directories = [project, other],
            Index = AssetIndex.Create(listings, [project, other], "Built"),
        };
    }
}
