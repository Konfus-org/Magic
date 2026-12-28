using Magic.Threading;
using Xunit;

namespace Magic.Tests.Threading;

/// <summary>
/// The newest value that one thread gives to another.
/// </summary>
public sealed class MailboxTests
{
    [Fact]
    public void TakeNewestGivesNullBeforeAPublish()
    {
        Mailbox<Box> mailbox = new();
        mailbox.Back.Value = 1;

        Box? taken = mailbox.TakeNewest();

        Assert.Null(taken);
    }

    [Fact]
    public void TakeNewestLeavesOutAnOlderValueThatNothingTook()
    {
        Mailbox<Box> mailbox = new();
        mailbox.Back.Value = 1;
        mailbox.Publish();
        mailbox.Back.Value = 2;
        mailbox.Publish();

        Box? taken = mailbox.TakeNewest();

        Assert.Equal(2, taken?.Value);
    }

    [Fact]
    public void TakeNewestGivesTheLastValueAgainWhenNoneIsNewer()
    {
        Mailbox<Box> mailbox = new();
        mailbox.Back.Value = 1;
        mailbox.Publish();
        Box? first = mailbox.TakeNewest();

        Box? second = mailbox.TakeNewest();

        Assert.Same(first, second);
    }

    [Fact]
    public void AValueThatWasTakenIsNotWrittenWhileItIsTheNewest()
    {
        Mailbox<Box> mailbox = new();
        mailbox.Publish();
        Box? taken = mailbox.TakeNewest();

        mailbox.Publish();

        Assert.NotSame(taken, mailbox.Back);
    }

    [Fact]
    public void AValueIsWrittenAgainAfterANewerOneWasTaken()
    {
        Mailbox<Box> mailbox = new();
        mailbox.Publish();
        Box? first = mailbox.TakeNewest();
        mailbox.Publish();
        mailbox.TakeNewest();

        mailbox.Publish();

        Assert.Same(first, mailbox.Back);
    }

    private sealed class Box
    {
        public int Value { get; set; }
    }
}
