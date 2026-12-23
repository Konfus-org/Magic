using Magic.Media.Pipeline;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// A folder that holds assets, and the root of their asset paths.
/// </summary>
public sealed class AssetDirectoryTests
{
    [Theory]
    [InlineData("C:/Project/Notes/First.note")]
    [InlineData("C:\\Project\\Notes\\First.note")]
    public void GetPathGivesThePathUnderTheRootWithSlashes(string file)
    {
        AssetDirectory directory = new("C:/Project", "Tests");

        string path = directory.GetPath(file);

        Assert.Equal("Tests/Notes/First.note", path);
    }

    [Fact]
    public void FindFileGivesTheFileOfAPathUnderTheRoot()
    {
        AssetDirectory directory = new("C:/Project", "Tests");

        string? file = directory.FindFile("Tests/Notes/First.note");

        Assert.Equal("C:/Project/Notes/First.note", file);
    }

    [Fact]
    public void FindFileGivesTheFolderForTheRoot()
    {
        AssetDirectory directory = new("C:/Project", "Tests");

        string? file = directory.FindFile("Tests");

        Assert.Equal("C:/Project", file);
    }

    [Fact]
    public void FindFileGivesNullForAPathUnderAnotherRoot()
    {
        AssetDirectory directory = new("C:/Project", "Tests");

        string? file = directory.FindFile("TestsOfAnother/First.note");

        Assert.Null(file);
    }

    [Theory]
    [InlineData("C:/Project/First.note", true)]
    [InlineData("C:\\Project\\Notes\\First.note", true)]
    [InlineData("c:/project/First.note", true)]
    [InlineData("C:/ProjectOfAnother/First.note", false)]
    [InlineData("C:/Project", false)]
    public void HoldsIsTrueOnlyForAFileUnderTheFolder(string file, bool expected)
    {
        AssetDirectory directory = new("C:/Project", "Tests");

        bool holds = directory.Holds(file);

        Assert.Equal(expected, holds);
    }
}
