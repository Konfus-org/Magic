using Magic.Media.Pipeline;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// A folder that holds assets, and the root of their asset paths.
/// </summary>
public sealed class AssetDirectoryTests
{
    [Theory]
    [InlineData("Work/Project/Notes/First.note")]
    [InlineData("Work\\Project\\Notes\\First.note")]
    public void GetPathGivesThePathUnderTheRootWithSlashes(string file)
    {
        AssetDirectory directory = new("Work/Project", "Tests");

        string path = directory.GetPath(file);

        Assert.Equal("Tests/Notes/First.note", path);
    }

    [Fact]
    public void FindFileGivesTheFileOfAPathUnderTheRoot()
    {
        AssetDirectory directory = new("Work/Project", "Tests");

        string? file = directory.FindFile("Tests/Notes/First.note");

        Assert.Equal("Work/Project/Notes/First.note", file);
    }

    [Fact]
    public void FindFileGivesTheFolderForTheRoot()
    {
        AssetDirectory directory = new("Work/Project", "Tests");

        string? file = directory.FindFile("Tests");

        Assert.Equal("Work/Project", file);
    }

    [Fact]
    public void FindFileGivesNullForAPathUnderAnotherRoot()
    {
        AssetDirectory directory = new("Work/Project", "Tests");

        string? file = directory.FindFile("TestsOfAnother/First.note");

        Assert.Null(file);
    }

    [Theory]
    [InlineData("Work/Project/First.note", true)]
    [InlineData("Work\\Project\\Notes\\First.note", true)]
    [InlineData("work/project/First.note", true)]
    [InlineData("Work/ProjectOfAnother/First.note", false)]
    [InlineData("Work/Project", false)]
    public void HoldsIsTrueOnlyForAFileUnderTheFolder(string file, bool expected)
    {
        AssetDirectory directory = new("Work/Project", "Tests");

        bool holds = directory.HasFile(file);

        Assert.Equal(expected, holds);
    }
}
