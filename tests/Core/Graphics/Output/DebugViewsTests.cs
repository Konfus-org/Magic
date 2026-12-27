using Magic.Graphics.Output;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Output;

/// <summary>
/// The debug views that the gems register, and the one that is shown: a registered view by its key, or the final
/// picture.
/// </summary>
public sealed class DebugViewsTests
{
    [Fact]
    public void ARegisteredViewIsShownByItsKey()
    {
        DebugViews views = new(new Log(new FakeTime()));
        DebugView depth = new("Tests", "Depth", "The depth of the output");
        using Subscription registered = views.Register("Tests", [depth]);

        views.Shown = depth.Key;

        Assert.Equal(depth, views.ShownView);
    }

    [Fact]
    public void AKeyThatNoViewHasKeepsWhatIsShown()
    {
        DebugViews views = new(new Log(new FakeTime()));
        DebugView depth = new("Tests", "Depth", "The depth of the output");
        using Subscription registered = views.Register("Tests", [depth]);
        views.Shown = depth.Key;

        views.Shown = "Tests.Absent";

        Assert.Equal(depth.Key, views.Shown);
    }

    [Fact]
    public void TheFinalPictureShowsNoView()
    {
        DebugViews views = new(new Log(new FakeTime()));
        DebugView depth = new("Tests", "Depth", "The depth of the output");
        using Subscription registered = views.Register("Tests", [depth]);
        views.Shown = depth.Key;

        views.Shown = DebugViews.Final;

        Assert.Null(views.ShownView);
    }

    [Fact]
    public void ASecondViewWithTheSameKeyIsRefused()
    {
        DebugViews views = new(new Log(new FakeTime()));
        DebugView depth = new("Tests", "Depth", "The depth of the output");
        using Subscription first = views.Register("Shed", [depth]);

        using Subscription second = views.Register(
            "Barn",
            [new DebugView("Tests", "Depth", "Another view of the depth")]
        );

        Assert.Equal([depth], views.All);
    }

    [Fact]
    public void AViewThatItsGemTakesAwayIsNotListed()
    {
        DebugViews views = new(new Log(new FakeTime()));
        Subscription registered = views.Register("Tests", [new DebugView("Tests", "Depth", "The depth of the output")]);

        registered.Dispose();

        Assert.Empty(views.All);
    }

    [Fact]
    public void TheFinalPictureIsShownWhenTheShownViewIsTakenAway()
    {
        DebugViews views = new(new Log(new FakeTime()));
        DebugView depth = new("Tests", "Depth", "The depth of the output");
        Subscription registered = views.Register("Tests", [depth]);
        views.Shown = depth.Key;

        registered.Dispose();

        Assert.Equal(DebugViews.Final, views.Shown);
    }
}
