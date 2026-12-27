using System.Linq;
using Magic.Events;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Events;

/// <summary>
/// The messages between the gems: published at any time, and read in the frame after.
/// </summary>
public sealed class EventCoordinatorTests
{
    [Fact]
    public void AFrameHasTheMessagesPublishedBeforeItInTheirOrder()
    {
        using TestRun run = new();
        EventCoordinator events = run.Get<EventCoordinator>();
        events.Publish(new AssetChanged(1, null));
        events.Publish(new AssetChanged(2, null));

        Frame frame = run.CreateNextFrame();

        Assert.Equal([1, 2], GetIds(frame));
    }

    [Fact]
    public void AMessageIsInOneFrameOnly()
    {
        using TestRun run = new();
        run.Get<EventCoordinator>().Publish(new AssetChanged(1, null));
        run.CreateNextFrame();

        Frame second = run.CreateNextFrame();

        Assert.Empty(GetIds(second));
    }

    [Fact]
    public void AMessagePublishedDuringAFrameIsNotInThatFrame()
    {
        using TestRun run = new();
        EventCoordinator events = run.Get<EventCoordinator>();
        events.Publish(new AssetChanged(1, null));
        Frame frame = run.CreateNextFrame();

        events.Publish(new AssetChanged(2, null));

        Assert.Equal([1], GetIds(frame));
    }

    [Fact]
    public void AMessageThatAReaderHandledIsNotGivenToTheNextReader()
    {
        using TestRun run = new();
        EventCoordinator events = run.Get<EventCoordinator>();
        events.Publish(new AssetChanged(1, null));
        events.Publish(new AssetChanged(2, null));
        Frame frame = run.CreateNextFrame();

        frame.Events.Get<AssetChanged>()[0].IsHandled = true;

        Assert.Equal([2], GetIds(frame));
    }

    private static ulong[] GetIds(in Frame frame) =>
        [.. frame.Events.Get<AssetChanged>().ToArray().Select(static changed => changed.Id)];
}
