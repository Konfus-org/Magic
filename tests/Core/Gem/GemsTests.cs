using System.Text.Json.Serialization;
using Magic.CLI;
using Magic.Ecs;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Scripting;
using Magic.Setting;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using ILogSink = Magic.Debugging.ILogSink;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Gem;

/// <summary>
/// The gems of one run: what a run makes from their registrations, what it runs each frame, and what ends with it.
/// </summary>
/// <remarks>
/// Each test makes a run over Core's own registration and the gems that it describes, with a file system in memory
/// and no GPU.
/// </remarks>
[Collection<ArchWorlds>]
public sealed partial class GemsTests
{
    private const string Marker = "A line that the test logs.";

    [Fact]
    public void PartsAreMadeInTheOrderThatTheGemProvidesThem()
    {
        List<string> made = [];
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        using Gems gems = new([Describe("Logging", gem => gem.Provides(_ => lines))], CreateServices(app, log));

        log.Info(Marker);

        Assert.Contains(Marker, lines.Messages);
    }

    [Fact]
    public void APartProvidedAsTwoTypesGetsEachLineOneTime()
    {
        Lines lines = new();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        RegisteredGem gem = Describe(
            "Logging",
            gem => gem.Provides(_ => lines).Provides<ILogSink>(services => services.Get<Lines>())
        );
        using Gems gems = new([gem], CreateServices(app, log));

        log.Info(Marker);

        Assert.Single(lines.Messages, Marker);
    }

    [Fact]
    public void HooksOfOneKindRunInTheOrderOfTheirCalls()
    {
        List<string> calls = [];
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        using App app = CreateApp();
        RegisteredGem gem = Describe("Stepped", gem => gem.FixedUpdate(_ => (in Frame _) => calls.Add("step")));
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatProvidesWhatAnotherGemProvidesIsNotStarted()
    {
        List<string> calls = [];
        using App app = CreateApp();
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
    public void AGemThatProvidesWhatCoreProvidesIsNotStarted()
    {
        List<string> calls = [];
        using App app = CreateApp();
        RegisteredGem gem = Describe(
            "Clashing",
            gem => gem.Provides(_ => new ScriptTypes()).Update(_ => () => calls.Add("Clashing"))
        );
        using Gems gems = new([gem], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void PartsEndLastMadeFirst()
    {
        List<string> ended = [];
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        using App app = CreateApp();
        RegisteredGem gem = Describe("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));
        Services services = CreateServices(app);

        using Gems gems = new([gem], services);

        Assert.True(services.Get<ComponentTypes>().Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AComponentOfAGemGoesWhenTheRunEnds()
    {
        using App app = CreateApp();
        RegisteredGem gem = Describe("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));
        Services services = CreateServices(app);
        Gems gems = new([gem], services);

        gems.Dispose();

        Assert.False(services.Get<ComponentTypes>().Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AScriptOfAGemIsMadeByItsNameWhileTheRunLives()
    {
        using App app = CreateApp();
        Services services = CreateServices(app);

        using Gems gems = new([Describe("Scripted", gem => gem.Script<Greeter>())], services);

        Assert.IsType<Greeter>(services.Get<ScriptTypes>().Find(nameof(Greeter)).Value?.Create());
    }

    [Fact]
    public void AScriptOfAGemTakesAPartOfTheRunInItsConstructor()
    {
        using App app = CreateApp();
        Services services = CreateServices(app);
        RegisteredGem gem = Describe(
            "Scripted",
            gem => gem.Provides(_ => new Lender([])).Script(services => new Debtor(services.Get<Lender>()))
        );
        using Gems gems = new([gem], services);
        ScriptType? type = services.Get<ScriptTypes>().Find(nameof(Debtor)).Value;

        IScript? made = type?.Create();

        Assert.Same(services.Get<Lender>(), Assert.IsType<Debtor>(made).Lender);
    }

    [Fact]
    public void AScriptOfAGemGoesWhenTheRunEnds()
    {
        using App app = CreateApp();
        Services services = CreateServices(app);
        Gems gems = new([Describe("Scripted", gem => gem.Script<Greeter>())], services);

        gems.Dispose();

        Assert.False(services.Get<ScriptTypes>().Find(nameof(Greeter)).Ok);
    }

    [Fact]
    public void AGemWhosePartThrowsRunsNoHook()
    {
        List<string> calls = [];
        using App app = CreateApp();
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
        using App app = CreateApp();
        RegisteredGem broken = Describe("Broken", gem => gem.Provides<Lender>(_ => throw new FormatException()));
        RegisteredGem sound = Describe("Sound", gem => gem.Update(_ => () => calls.Add("Sound")));
        using Gems gems = new([broken, sound], CreateServices(app));

        gems.Update(CreateFrame());

        Assert.Equal(["Sound"], calls);
    }

    [Fact]
    public void AGemThatTakesAPartOfAGemThatWasNotStartedIsNotStarted()
    {
        List<string> calls = [];
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        using App app = CreateApp();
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
        using App app = CreateApp();
        RegisteredGem gem = Describe("Lending", gem => gem.Provides(_ => new Lender(made)));
        Gems first = new([gem], CreateServices(app));
        first.Dispose();

        using Gems second = new([gem], CreateServices(app));

        Assert.Equal(["Lender", "Lender"], made);
    }

    [Fact]
    public void TwoRunsWithDifferentGemsDoNotReadTheTypesOfEachOther()
    {
        using TestRun marks = new(static gem => gem.Json(GemsTestsJson.Default));
        using TestRun notes = new(static gem => gem.Json(GemsTestsNoteJson.Default));

        bool[] readByMarks = FindJsonTypes(marks);
        bool[] readByNotes = FindJsonTypes(notes);

        Assert.Equal([true, false], readByMarks);
        Assert.Equal([false, true], readByNotes);
    }

    [Fact]
    public void TwoRunsWithDifferentGemsDoNotSeeTheComponentsOfEachOther()
    {
        using TestRun marks = new(static gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));
        using TestRun flags = new(static gem => gem.Component(GemsTestsJson.Default.GemsTestsFlag));

        bool[] seenByMarks = FindComponents(marks);
        bool[] seenByFlags = FindComponents(flags);

        Assert.Equal([true, false], seenByMarks);
        Assert.Equal([false, true], seenByFlags);
    }

    [Fact]
    public void ASinkOfTheNextRunGetsTheLinesFromBetweenTheRuns()
    {
        Lines lines = new();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Gems first = new([], CreateServices(app, log));
        first.Dispose();
        log.Info(Marker);

        using Gems second = new([Describe("Logging", gem => gem.Provides(_ => lines))], CreateServices(app, log));

        Assert.Contains(Marker, lines.Messages);
    }

    private static App CreateApp() => new(new FakeTime(), _ => { }, new Log(new FakeTime()));

    // What the host adds before the parts of a run, which starts only for a project: the log, the application, its
    // settings, the file system and its folders, the clock and the terminal.
    private static Services CreateServices(App app, Log? log = null)
    {
        log ??= new Log(new FakeTime());
        MemoryFileSystem files = new();
        Folders folders = TestFolders.Create();
        app.Project = new Project
        {
            Name = "Tests",
            Gems = [],
            Path = "Tests.magic",
        };
        app.Start();
        Services services = new();
        services.Add(log);
        services.Add(app);
        services.Add(new Settings(app, files, folders, JsonDialect.CreateCore(), canRestart: true, log));
        services.Add<IFileSystem>(files);
        services.Add(folders);
        services.Add<TimeProvider>(new FakeTime());
        services.Add<ITerminal>(new FakeTerminal());

        return services;
    }

    // A gem with the name name and what register describes.
    private static RegisteredGem Describe(string name, Action<GemDescription> register) =>
        new(name, "Tests", string.Empty, new Version(1, 0, 0), GemDescription.Describe(name, register), [], null);

    // Whether the dialect of the run reads a mark, and whether it reads a note.
    private static bool[] FindJsonTypes(TestRun run)
    {
        JsonDialect json = run.Get<JsonDialect>();

        return [json.FindJsonType(typeof(GemsTestsMark)).Ok, json.FindJsonType(typeof(Note)).Ok];
    }

    // Whether the run finds the mark, and whether it finds the flag.
    private static bool[] FindComponents(TestRun run) =>
        [
            run.Get<ComponentTypes>().Find(nameof(GemsTestsMark)).Ok,
            run.Get<ComponentTypes>().Find(nameof(GemsTestsFlag)).Ok,
        ];

    private static Frame CreateFrame() =>
        new()
        {
            Index = 0,
            AppSec = 0,
            AppDeltaSec = 0,
            SimSec = 0,
            SimDeltaSec = 0,
        };

    private sealed class Lender
    {
        public Lender(List<string> made) => made.Add(nameof(Lender));
    }

    private sealed class Keeper
    {
        public Keeper(List<string> made) => made.Add(nameof(Keeper));
    }

    private sealed class Borrower
    {
        public Borrower(Lender lender, List<string> made)
        {
            Lender = lender;
            made.Add(nameof(Borrower));
        }

        public Lender Lender { get; }
    }

    private sealed class Ender(string name, List<string> ended) : IDisposable
    {
        public void Dispose() => ended.Add(name);
    }

    // A second part that says when it ends, as the services hold one part of each type.
    private sealed class LastEnder(string name, List<string> ended) : IDisposable
    {
        public void Dispose() => ended.Add(name);
    }

    private sealed class EndingSink(List<string> ended) : ILogSink, IDisposable
    {
        public void Dispose() => ended.Add("sink");

        public void Write(in Log.Entry line) { }
    }

    private sealed class Greeter : IScript;

    private sealed class Debtor(Lender lender) : IScript
    {
        public Lender Lender => lender;
    }

    // What the files of another gem hold.
    private sealed record Note(string Text);

    [JsonSerializable(typeof(GemsTestsMark))]
    [JsonSerializable(typeof(GemsTestsFlag))]
    private sealed partial class GemsTestsJson : JsonSerializerContext;

    [JsonSerializable(typeof(Note))]
    private sealed partial class GemsTestsNoteJson : JsonSerializerContext;
}

/// <summary>
/// A component of a gem in <see cref="GemsTests"/>.
/// </summary>
internal struct GemsTestsMark : IComponent
{
    public int Value;
}

/// <summary>
/// A component of another gem in <see cref="GemsTests"/>.
/// </summary>
internal struct GemsTestsFlag : IComponent
{
    public int Value;
}
