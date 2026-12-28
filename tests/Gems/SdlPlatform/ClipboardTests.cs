using Magic.Testing;
using Magic.Threading;
using Xunit;

namespace Magic.SdlPlatform.Tests;

/// <summary>
/// The text of the clipboard, and what the platform thread gets to hand to the OS.
/// </summary>
public sealed class ClipboardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheClipboardHoldsTheTextThatWasSet(bool hasWindow)
    {
        using TestRun run = new();

        Clipboard clipboard = new(new WindowHandoff(hasWindow), run.Get<Threads>()) { Text = "copied" };

        Assert.Equal("copied", clipboard.Text);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "copied")]
    public void TheTextGoesToTheOsOnlyWithAWindow(bool hasWindow, string? expected)
    {
        using TestRun run = new();
        WindowHandoff handoff = new(hasWindow);

        _ = new Clipboard(handoff, run.Get<Threads>()) { Text = "copied" };

        Assert.Equal(expected, handoff.ClipboardToSet);
    }

    [Fact]
    public void ASetFromAnotherThreadThrows()
    {
        using TestRun run = new();
        Clipboard clipboard = new(new WindowHandoff(true), run.Get<Threads>());

        Exception? thrown = run.Wait(
            Task.Run(() => Record.Exception(() => clipboard.Text = "copied"), CancellationToken.None)
        );

        Assert.IsType<InvalidOperationException>(thrown);
    }
}
