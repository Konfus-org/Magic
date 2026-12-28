using System.Collections.Immutable;
using System.Drawing;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Utils;

/// <summary>
/// A value as a person types it and reads it.
/// </summary>
public sealed class ValueTextTests
{
    [Fact]
    public void OneWordIsReadAsTheType()
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(run.Get<JsonDialect>(), typeof(Transparency), ["masked"]);

        Assert.Equal(Transparency.Masked, read.Value);
    }

    [Fact]
    public void EachWordIsAnElementOfAList()
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(
            run.Get<JsonDialect>(),
            typeof(ImmutableArray<string>),
            ["door", "window"]
        );

        Assert.Equal(["door", "window"], Assert.IsType<ImmutableArray<string>>(read.Value));
    }

    [Theory]
    [InlineData("2560", "1440")]
    [InlineData("""{"width":2560,"height":1440}""")]
    public void AValueOfTwoPartsIsReadFromAWordForEachPartOrFromItsJson(params string[] words)
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(run.Get<JsonDialect>(), typeof(Size), words);

        Assert.Equal(new Size(2560, 1440), read.Value);
    }

    [Fact]
    public void AWordTooManyFailsWithTheNamesOfTheParts()
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(run.Get<JsonDialect>(), typeof(Size), ["1", "2", "3"]);

        Assert.Contains("Width, Height", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void NoWordFailsWithTheType()
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(run.Get<JsonDialect>(), typeof(Size), []);

        Assert.Contains(nameof(Size), read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ANumberThatIsNoneOfTheChoicesFails()
    {
        using TestRun run = new();

        Result<object> read = ValueText.Parse(run.Get<JsonDialect>(), typeof(Transparency), ["9"]);

        Assert.Contains(nameof(Transparency.Masked), read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueOfTwoPartsIsShownAsAWordForEachPart()
    {
        using TestRun run = new();

        string text = ValueText.Format(run.Get<JsonDialect>(), new Size(2560, 1440));

        Assert.Equal("2560 1440", text);
    }

    [Theory]
    [InlineData("door", "door")]
    [InlineData("a door", "\"a door\"")]
    [InlineData("true", "\"true\"")]
    [InlineData("12", "\"12\"")]
    public void TextIsShownInQuotesOnlyWhenItIsNotReadBackWithoutThem(string value, string expected)
    {
        using TestRun run = new();

        string text = ValueText.Format(run.Get<JsonDialect>(), value);

        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData(" 2560  1440 ", new[] { "2560", "1440" })]
    [InlineData(""" {"x": 1, "y": 2} """, new[] { """{"x": 1, "y": 2}""" })]
    [InlineData("\"a door\"", new[] { "\"a door\"" })]
    public void SplitGivesTheWordsAndKeepsJsonWhole(string text, string[] expected)
    {
        string[] words = ValueText.Split(text);

        Assert.Equal(expected, words);
    }
}
