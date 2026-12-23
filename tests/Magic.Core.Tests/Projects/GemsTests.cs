using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Files;
using Magic.Projects;
using Magic.Scripting;
using Magic.Testing;
using Xunit;
using ILogSink = Magic.Debugging.ILogSink;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Projects;

/// <summary>
/// The gems of one run: what a run makes from their registrations, what it runs each frame, and what ends with it.
/// </summary>
/// <remarks>
/// Each test makes a run over Core's own registration and the gems that it describes, with a file system in memory
/// and no GPU.
/// </remarks>
public sealed partial class GemsTests
{
    private const string Marker = "A line that the test logs.";

    [Fact]
    public void PartsAreMadeInTheOrderThatTheGemProvidesThem()
    {
        List<string> made = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Ordered",
            gem => gem.Provides(_ => new Lender(made)).Provides(_ => new Keeper(made))
        );

        using Gems gems = new([gem], CreateServices(app));

        Assert.Equal(["Lender", "Keeper"], made);
    }

    [Fact]
    public void APartIsMadeBeforeThePartThatTakesIt()
    {
        List<string> made = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Taking",
            gem => gem.Provides(services => new Borrower(services.Get<Lender>(), made)).Provides(_ => new Lender(made))
        );

        using Gems gems = new([gem], CreateServices(app));

        Assert.Equal(["Lender", "Borrower"], made);
    }

    [Fact]
    public void APartOfAGemListedLaterIsMadeWhenAnEarlierGemTakesIt()
    {
        List<string> made = [];
        using App app = new();
        RegisteredGem borrowing = Describe(
            "Borrowing",
            gem => gem.Provides(services => new Borrower(services.Get<Lender>(), made))
        );
        RegisteredGem lending = Describe("Lending", gem => gem.Provides(_ => new Lender(made)));

        using Gems gems = new([borrowing, lending], CreateServices(app));

        Assert.Equal(["Lender", "Borrower"], made);
    }

    [Fact]
    public void APartThatIsALogSinkGetsTheLinesOfTheRun()
    {
        Lines lines = new();
        using App app = new();
        using Gems gems = new([Describe("Logging", gem => gem.Provides(_ => lines))], CreateServices(app));

        Log.Info(Marker);

        Assert.Contains(Marker, lines.Messages);
    }

    [Fact]
    public void APartProvidedAsTwoTypesGetsEachLineOneTime()
    {
        Lines lines = new();
        using App app = new();
        RegisteredGem gem = Describe(
            "Logging",
            gem => gem.Provides(_ => lines).Provides<ILogSink>(services => services.Get<Lines>())
        );
        using Gems gems = new([gem], CreateServices(app));

        Log.Info(Marker);

        Assert.Single(lines.Messages, Marker);
    }

    [Fact]
    public void HooksOfOneKindRunInTheOrderOfTheirCalls()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Hooked",
            gem => gem.Update(_ => () => calls.Add("first")).Update(_ => () => calls.Add("second"))
        );
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Equal(["first", "second"], calls);
    }

    [Fact]
    public void GemsRunAHookInTheOrderThatTheyWereMade()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem early = Describe("Early", gem => gem.LateUpdate(_ => () => calls.Add("Early")));
        RegisteredGem late = Describe("Late", gem => gem.LateUpdate(_ => () => calls.Add("Late")));
        using Gems gems = new([early, late], CreateServices(app));

        gems.LateUpdate(CreateFrame());

        Assert.Equal(["Early", "Late"], calls);
    }

    [Fact]
    public void AHookOfTheFixedStepDoesNotRunInTheUpdate()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem gem = Describe("Stepped", gem => gem.FixedUpdate(_ => (in Frame _) => calls.Add("step")));
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatProvidesWhatAnotherGemProvidesIsNotMade()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem first = Describe("First", gem => gem.Provides(_ => new Lender([])));
        RegisteredGem second = Describe(
            "Second",
            gem => gem.Provides(_ => new Lender([])).Update(_ => () => calls.Add("Second"))
        );
        using Gems gems = new([first, second], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatProvidesWhatCoreProvidesIsNotMade()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Clashing",
            gem => gem.Provides(_ => new Scripts()).Update(_ => () => calls.Add("Clashing"))
        );
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void PartsEndLastMadeFirst()
    {
        List<string> ended = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Ending",
            gem => gem.Provides(_ => new Ender("first", ended)).Provides(_ => new LastEnder("second", ended))
        );
        Gems gems = new([gem], CreateServices(app));

        gems.Dispose();

        Assert.Equal(["second", "first"], ended);
    }

    [Fact]
    public void APartThatIsALogSinkEndsAfterEachOtherPart()
    {
        List<string> ended = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Ending",
            gem => gem.Provides(_ => new Ender("part", ended)).Provides(_ => new EndingSink(ended))
        );
        Gems gems = new([gem], CreateServices(app));

        gems.Dispose();

        Assert.Equal(["part", "sink"], ended);
    }

    [Fact]
    public void AComponentOfAGemIsFoundByItsNameWhileTheRunLives()
    {
        using App app = new();
        RegisteredGem gem = Describe("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));

        using Gems gems = new([gem], CreateServices(app));

        Assert.True(ComponentDefinitions.Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AComponentOfAGemGoesWhenTheRunEnds()
    {
        using App app = new();
        RegisteredGem gem = Describe("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));
        Gems gems = new([gem], CreateServices(app));

        gems.Dispose();

        Assert.False(ComponentDefinitions.Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AScriptOfAGemIsMadeByItsNameWhileTheRunLives()
    {
        using App app = new();
        Services services = CreateServices(app);

        using Gems gems = new([Describe("Scripted", gem => gem.Script<Greeter>())], services);

        Assert.IsType<Greeter>(services.Get<Scripts>().Make(nameof(Greeter)).Value);
    }

    [Fact]
    public void AScriptOfAGemGoesWhenTheRunEnds()
    {
        using App app = new();
        Services services = CreateServices(app);
        Gems gems = new([Describe("Scripted", gem => gem.Script<Greeter>())], services);

        gems.Dispose();

        Assert.False(services.Get<Scripts>().Make(nameof(Greeter)).Ok);
    }

    [Fact]
    public void AGemWhosePartThrowsRunsNoHook()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Broken",
            gem => gem.Provides<Lender>(_ => throw new FormatException()).Update(_ => () => calls.Add("Broken"))
        );
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemWhosePartThrowsDoesNotStopTheGemsAfterIt()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem broken = Describe("Broken", gem => gem.Provides<Lender>(_ => throw new FormatException()));
        RegisteredGem sound = Describe("Sound", gem => gem.Update(_ => () => calls.Add("Sound")));
        using Gems gems = new([broken, sound], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Equal(["Sound"], calls);
    }

    [Fact]
    public void AGemThatTakesAPartOfAGemThatWasNotMadeIsNotMade()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem broken = Describe("Broken", gem => gem.Provides<Lender>(_ => throw new FormatException()));
        RegisteredGem needing = Describe(
            "Needing",
            gem =>
                gem.Provides(services => new Borrower(services.Get<Lender>(), []))
                    .Update(_ => () => calls.Add("Needing"))
        );
        using Gems gems = new([broken, needing], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatThrowsInAHookRunsNoMoreHooks()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem gem = Describe(
            "Throwing",
            gem =>
                gem.Update(_ =>
                    () =>
                    {
                        calls.Add("Throwing");

                        throw new FormatException();
                    }
                )
        );
        using Gems gems = new([gem], CreateServices(app));
        gems.Update(CreateFrame());

        gems.Update(CreateFrame());

        Assert.Single(calls);
    }

    [Fact]
    public void AGemThatThrowsInAHookDoesNotStopTheGemsAfterIt()
    {
        List<string> calls = [];
        using App app = new();
        RegisteredGem throwing = Describe("Throwing", gem => gem.Update(_ => () => throw new FormatException()));
        RegisteredGem sound = Describe("Sound", gem => gem.Update(_ => () => calls.Add("Sound")));
        using Gems gems = new([throwing, sound], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Equal(["Sound"], calls);
    }

    [Fact]
    public void ASecondRunMakesEachPartAgain()
    {
        List<string> made = [];
        using App app = new();
        RegisteredGem gem = Describe("Lending", gem => gem.Provides(_ => new Lender(made)));
        Gems first = new([gem], CreateServices(app));
        first.Dispose();

        using Gems second = new([gem], CreateServices(app));

        Assert.Equal(["Lender", "Lender"], made);
    }

    [Fact]
    public void ASinkOfTheNextRunGetsTheLinesFromBetweenTheRuns()
    {
        Lines lines = new();
        using App app = new();
        Gems first = new([], CreateServices(app));
        first.Dispose();
        Log.Info(Marker);

        using Gems second = new([Describe("Logging", gem => gem.Provides(_ => lines))], CreateServices(app));

        Assert.Contains(Marker, lines.Messages);
    }

    /// <summary>
    /// What the host adds before the parts of a run: the application, its settings and the file system.
    /// </summary>
    private static Services CreateServices(App app)
    {
        MemoryFileSystem files = new();
        Services services = new();
        services.Add(app);
        services.Add(new Settings(app, files));
        services.Add<IFileSystem>(files);

        return services;
    }

    /// <summary>
    /// A gem with the name <paramref name="name"/> and what <paramref name="register"/> describes.
    /// </summary>
    private static RegisteredGem Describe(string name, Action<GemDescription> register) =>
        new(name, "Tests", string.Empty, new Version(1, 0, 0), GemDescription.Describe(name, register), [], null);

    private static Frame CreateFrame() =>
        new()
        {
            Index = 0,
            AppSec = 0,
            AppDeltaSec = 0,
            SimSec = 0,
            SimDeltaSec = 0,
        };

    /// <summary>
    /// A part that takes nothing, and adds its name to the list that it gets when it is made.
    /// </summary>
    private sealed class Lender
    {
        public Lender(List<string> made) => made.Add(nameof(Lender));
    }

    /// <summary>
    /// A second part that takes nothing.
    /// </summary>
    private sealed class Keeper
    {
        public Keeper(List<string> made) => made.Add(nameof(Keeper));
    }

    /// <summary>
    /// A part that takes a <see cref="Lender"/>.
    /// </summary>
    private sealed class Borrower
    {
        public Borrower(Lender lender, List<string> made)
        {
            Lender = lender;
            made.Add(nameof(Borrower));
        }

        public Lender Lender { get; }
    }

    /// <summary>
    /// A part that adds <paramref name="name"/> to <paramref name="ended"/> when it ends.
    /// </summary>
    private sealed class Ender(string name, List<string> ended) : IDisposable
    {
        public void Dispose() => ended.Add(name);
    }

    /// <summary>
    /// A second part that says when it ends, as the services hold one part of each type.
    /// </summary>
    private sealed class LastEnder(string name, List<string> ended) : IDisposable
    {
        public void Dispose() => ended.Add(name);
    }

    /// <summary>
    /// A log sink that keeps the message of each line.
    /// </summary>
    private sealed class Lines : ILogSink
    {
        public List<string> Messages { get; } = [];

        public void Write(in Log.Entry line) => Messages.Add(line.Message);
    }

    /// <summary>
    /// A log sink that adds "sink" to <paramref name="ended"/> when it ends.
    /// </summary>
    private sealed class EndingSink(List<string> ended) : ILogSink, IDisposable
    {
        public void Dispose() => ended.Add("sink");

        public void Write(in Log.Entry line) { }
    }

    /// <summary>
    /// A script that does nothing.
    /// </summary>
    private sealed class Greeter : IScript;

    [JsonSerializable(typeof(GemsTestsMark))]
    private sealed partial class GemsTestsJson : JsonSerializerContext;
}

/// <summary>
/// A component of the gem in <see cref="GemsTests"/>, with a name that no other test uses.
/// </summary>
internal struct GemsTestsMark : IComponent
{
    public int Value;
}
