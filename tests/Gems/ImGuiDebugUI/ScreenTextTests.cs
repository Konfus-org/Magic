using System.Linq;
using System.Numerics;
using Magic.Media;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The text that shows over the game in a frame: what the gems show in it, and the logged lines that still stay.
/// </summary>
public sealed class ScreenTextTests
{
    private static readonly Color _green = new(0, 1, 0);

    [Fact]
    public void ALineShowsInOneFrame()
    {
        ScreenText text = new();
        text.Add("Lives: 3", _green);

        List<TextLine>[] frames = [Take(text, 0), Take(text, 0)];

        Assert.Equal(
            [
                [new TextLine("Lives: 3", _green)],
                [],
            ],
            frames
        );
    }

    [Fact]
    public void TextInTheWorldShowsInOneFrame()
    {
        ScreenText text = new();
        text.Add(new Vector3(1, 2, 3), "Door", _green, "It is locked.");
        List<WorldText> first = [];
        List<WorldText> second = [];

        text.Take(0, first, []);
        text.Take(0, second, []);

        Assert.Equal(
            [
                [new WorldText(new Vector3(1, 2, 3), "Door", _green, "It is locked.")],
                [],
            ],
            [first, second]
        );
    }

    [Fact]
    public void ALoggedLineStaysForItsSeconds()
    {
        ScreenText text = new();
        Write(text, "Saved", showForSec: 2);

        string[][] frames = [.. new double[] { 10, 12, 12.1 }.Select(nowSec => TakeTexts(text, nowSec))];

        Assert.Equal(
            [
                ["Saved"],
                ["Saved"],
                [],
            ],
            frames
        );
    }

    [Fact]
    public void TheLinesOfTheFrameComeBeforeTheLoggedOnes()
    {
        ScreenText text = new();
        Write(text, "Saved");
        text.Add("Lives: 3", _green);

        string[] shown = TakeTexts(text, 0);

        Assert.Equal(["Lives: 3", "Saved"], shown);
    }

    [Fact]
    public void InformationThatComesAgainShowsOneTimeWithItsCount()
    {
        ScreenText text = new();
        Write(text, "Saved");
        Write(text, "Saved");

        string[] shown = TakeTexts(text, 0);

        Assert.Equal(["Saved (x2)"], shown);
    }

    [Fact]
    public void ALineThatComesAgainStaysForItsSecondsFromThen()
    {
        ScreenText text = new();
        Write(text, "Saved", showForSec: 2);
        TakeTexts(text, 10);
        Write(text, "Saved", showForSec: 2);
        TakeTexts(text, 11);

        string[] shown = TakeTexts(text, 13);

        Assert.Equal(["Saved (x2)"], shown);
    }

    [Theory]
    [InlineData(Log.Level.Warn, 1, 0.376f)]
    [InlineData(Log.Level.Error, 1, 0)]
    [InlineData(Log.Level.Critical, 1, 0)]
    public void AFaultShowsBetweenMarksInItsColor(Log.Level level, float red, float green)
    {
        ScreenText text = new();
        Write(text, "No save", level);

        List<TextLine> shown = Take(text, 0);

        Assert.Equal([new TextLine("!!! No save !!!", new Color(red, green, 0))], shown);
    }

    [Fact]
    public void ALineThatIsNotForTheScreenDoesNotShow()
    {
        ScreenText text = new();
        Write(text, "Loaded 3 gems", isOnScreen: false);

        string[] shown = TakeTexts(text, 0);

        Assert.Empty(shown);
    }

    private static void Write(
        ScreenText text,
        string message,
        Log.Level level = Log.Level.Info,
        bool isOnScreen = true,
        float? showForSec = null
    ) => text.Write(new Log.Entry(default, level, message, 1, "Game.cs", 1, "Update", isOnScreen, showForSec));

    private static List<TextLine> Take(ScreenText text, double nowSec)
    {
        List<TextLine> lines = [];
        text.Take(nowSec, [], lines);

        return lines;
    }

    private static string[] TakeTexts(ScreenText text, double nowSec) =>
        [.. Take(text, nowSec).Select(static line => line.Text)];
}
