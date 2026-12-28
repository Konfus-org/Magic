using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Scripting;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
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
public sealed partial class GemsTests
{
    private const string Marker = "A line that the test logs.";

    [Fact]
    public void PartsAreMadeInTheOrderThatTheGemProvidesThem()
    {
        List<string> made = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Ordered",
            gem => gem.Provides(_ => new Lender(made)).Provides(_ => new Keeper(made))
        );

        using App run = CreateRun(process, [gem]);

        Assert.Equal(["Lender", "Keeper"], made);
    }

    [Fact]
    public void APartIsMadeBeforeThePartThatTakesIt()
    {
        List<string> made = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Taking",
            gem => gem.Provides(services => new Borrower(services.Get<Lender>(), made)).Provides(_ => new Lender(made))
        );

        using App run = CreateRun(process, [gem]);

        Assert.Equal(["Lender", "Borrower"], made);
    }

    [Fact]
    public void APartOfAGemListedLaterIsMadeWhenAnEarlierGemTakesIt()
    {
        List<string> made = [];
        using AppProcess process = CreateProcess();
        RegisteredGem borrowing = TestRun.CreateGem(
            "Borrowing",
            gem => gem.Provides(services => new Borrower(services.Get<Lender>(), made))
        );
        RegisteredGem lending = TestRun.CreateGem("Lending", gem => gem.Provides(_ => new Lender(made)));

        using App run = CreateRun(process, [borrowing, lending]);

        Assert.Equal(["Lender", "Borrower"], made);
    }

    [Fact]
    public void APartThatIsALogSinkGetsTheLinesOfTheRun()
    {
        Lines lines = new();
        Log log = new(new FakeTime());
        using AppProcess process = CreateProcess(log);
        using App run = CreateRun(process, [TestRun.CreateGem("Logging", gem => gem.Provides(_ => lines))], log);

        log.Info(Marker);

        Assert.Contains(Marker, lines.Messages);
    }

    [Fact]
    public void APartProvidedAsTwoTypesGetsEachLineOneTime()
    {
        Lines lines = new();
        Log log = new(new FakeTime());
        using AppProcess process = CreateProcess(log);
        RegisteredGem gem = TestRun.CreateGem(
            "Logging",
            gem => gem.Provides(_ => lines).Provides<ILogSink>(services => services.Get<Lines>())
        );
        using App run = CreateRun(process, [gem], log);

        log.Info(Marker);

        Assert.Single(lines.Messages, Marker);
    }

    [Fact]
    public void HooksOfOneKindRunInTheOrderOfTheirCalls()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Hooked",
            gem => gem.Update(_ => () => calls.Add("first")).Update(_ => () => calls.Add("second"))
        );
        using App run = CreateRun(process, [gem]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Equal(["first", "second"], calls);
    }

    [Fact]
    public void GemsRunAHookInTheOrderThatTheyWereMade()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem early = TestRun.CreateGem("Early", gem => gem.LateUpdate(_ => () => calls.Add("Early")));
        RegisteredGem late = TestRun.CreateGem("Late", gem => gem.LateUpdate(_ => () => calls.Add("Late")));
        using App run = CreateRun(process, [early, late]);

        run.Gems.LateUpdate(TestRun.CreateFrame());

        Assert.Equal(["Early", "Late"], calls);
    }

    [Fact]
    public void AHookOfTheFixedStepDoesNotRunInTheUpdate()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Stepped",
            gem => gem.FixedUpdate(_ => (in Frame _) => calls.Add("step"))
        );
        using App run = CreateRun(process, [gem]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatProvidesWhatAnotherGemProvidesIsNotStarted()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem first = TestRun.CreateGem("First", gem => gem.Provides(_ => new Lender([])));
        RegisteredGem second = TestRun.CreateGem(
            "Second",
            gem => gem.Provides(_ => new Lender([])).Update(_ => () => calls.Add("Second"))
        );
        using App run = CreateRun(process, [first, second]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatProvidesWhatCoreProvidesIsNotStarted()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Clashing",
            gem => gem.Provides(_ => new ScriptTypes()).Update(_ => () => calls.Add("Clashing"))
        );
        using App run = CreateRun(process, [gem]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void PartsEndLastMadeFirst()
    {
        List<string> ended = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Ending",
            gem => gem.Provides(_ => new Ender("first", ended)).Provides(_ => new LastEnder("second", ended))
        );
        App run = CreateRun(process, [gem]);

        run.Dispose();

        Assert.Equal(["second", "first"], ended);
    }

    [Fact]
    public void APartThatIsALogSinkEndsAfterEachOtherPart()
    {
        List<string> ended = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Ending",
            gem => gem.Provides(_ => new Ender("part", ended)).Provides(_ => new EndingSink(ended))
        );
        App run = CreateRun(process, [gem]);

        run.Dispose();

        Assert.Equal(["part", "sink"], ended);
    }

    [Fact]
    public void AComponentOfAGemIsFoundByItsNameWhileTheRunLives()
    {
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));

        using App run = CreateRun(process, [gem]);

        Assert.True(run.ComponentTypes.Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AComponentOfAGemGoesWhenTheRunEnds()
    {
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem("Marking", gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));
        App run = CreateRun(process, [gem]);

        run.Dispose();

        Assert.False(run.ComponentTypes.Find(nameof(GemsTestsMark)).Ok);
    }

    [Fact]
    public void AScriptOfAGemIsMadeByItsNameWhileTheRunLives()
    {
        using AppProcess process = CreateProcess();

        using App run = CreateRun(process, [TestRun.CreateGem("Scripted", gem => gem.Script<Greeter>())]);

        Assert.IsType<Greeter>(run.ScriptTypes.Find(nameof(Greeter)).Value?.Create());
    }

    [Fact]
    public void AScriptOfAGemTakesAPartOfTheRunInItsConstructor()
    {
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Scripted",
            gem => gem.Provides(_ => new Lender([])).Script(services => new Debtor(services.Get<Lender>()))
        );
        using App run = CreateRun(process, [gem]);
        ScriptType? type = run.ScriptTypes.Find(nameof(Debtor)).Value;

        IScript? made = type?.Create();

        Assert.Same(run.Services.Get<Lender>(), Assert.IsType<Debtor>(made).Lender);
    }

    [Fact]
    public void AScriptOfAGemGoesWhenTheRunEnds()
    {
        using AppProcess process = CreateProcess();
        App run = CreateRun(process, [TestRun.CreateGem("Scripted", gem => gem.Script<Greeter>())]);

        run.Dispose();

        Assert.False(run.ScriptTypes.Find(nameof(Greeter)).Ok);
    }

    [Fact]
    public void AGemWhosePartThrowsRunsNoHook()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
            "Broken",
            gem => gem.Provides<Lender>(_ => throw new FormatException()).Update(_ => () => calls.Add("Broken"))
        );
        using App run = CreateRun(process, [gem]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemWhosePartThrowsDoesNotStopTheGemsAfterIt()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem broken = TestRun.CreateGem(
            "Broken",
            gem => gem.Provides<Lender>(_ => throw new FormatException())
        );
        RegisteredGem sound = TestRun.CreateGem("Sound", gem => gem.Update(_ => () => calls.Add("Sound")));
        using App run = CreateRun(process, [broken, sound]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Equal(["Sound"], calls);
    }

    [Fact]
    public void AGemThatTakesAPartOfAGemThatWasNotStartedIsNotStarted()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem broken = TestRun.CreateGem(
            "Broken",
            gem => gem.Provides<Lender>(_ => throw new FormatException())
        );
        RegisteredGem needing = TestRun.CreateGem(
            "Needing",
            gem =>
                gem.Provides(services => new Borrower(services.Get<Lender>(), []))
                    .Update(_ => () => calls.Add("Needing"))
        );
        using App run = CreateRun(process, [broken, needing]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Empty(calls);
    }

    [Fact]
    public void AGemThatThrowsInAHookRunsNoMoreHooks()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem(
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
        using App run = CreateRun(process, [gem]);
        run.Gems.Update(TestRun.CreateFrame());

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Single(calls);
    }

    [Fact]
    public void AGemThatThrowsInAHookDoesNotStopTheGemsAfterIt()
    {
        List<string> calls = [];
        using AppProcess process = CreateProcess();
        RegisteredGem throwing = TestRun.CreateGem(
            "Throwing",
            gem => gem.Update(_ => () => throw new FormatException())
        );
        RegisteredGem sound = TestRun.CreateGem("Sound", gem => gem.Update(_ => () => calls.Add("Sound")));
        using App run = CreateRun(process, [throwing, sound]);

        run.Gems.Update(TestRun.CreateFrame());

        Assert.Equal(["Sound"], calls);
    }

    [Fact]
    public void ASecondRunMakesEachPartAgain()
    {
        List<string> made = [];
        using AppProcess process = CreateProcess();
        RegisteredGem gem = TestRun.CreateGem("Lending", gem => gem.Provides(_ => new Lender(made)));
        App first = CreateRun(process, [gem]);
        first.Dispose();

        using App second = CreateRun(process, [gem]);

        Assert.Equal(["Lender", "Lender"], made);
    }

    [Fact]
    public void ASettingOfAGemThatIsNotInTheNextRunIsNotFound()
    {
        using AppProcess process = CreateProcess();
        KeptSettings kept = new(canRestart: true);
        RegisteredGem gem = TestRun.CreateGem(
            "Lighting",
            gem => gem.Settings(GemsTestsJson.Default.Lantern, "Lantern")
        );
        App first = CreateRun(process, [gem], kept: kept);
        first.Dispose();

        // The host gives each run what the settings keep.
        using App second = CreateRun(process, [], kept: kept);

        Assert.False(second.Settings.Find("Lantern.Oil").Ok);
    }

    [Theory]
    [InlineData(typeof(GemsTestsMark), true)]
    [InlineData(typeof(Lender), false)]
    public void ARunReadsOnlyTheJsonTypesThatItsGemsDeclare(Type type, bool isRead)
    {
        using TestRun run = new(static gem => gem.Json(GemsTestsJson.Default));

        Result<JsonTypeInfo> found = run.Get<JsonDialect>().FindJsonType(type);

        Assert.Equal(isRead, found.Ok);
    }

    [Theory]
    [InlineData(nameof(GemsTestsMark), true)]
    [InlineData(nameof(GemsTestsFlag), false)]
    public void ARunKnowsOnlyTheComponentsThatItsGemsDeclare(string name, bool isKnown)
    {
        using TestRun run = new(static gem => gem.Component(GemsTestsJson.Default.GemsTestsMark));

        Result<ComponentType> found = run.Get<ComponentTypes>().Find(name);

        Assert.Equal(isKnown, found.Ok);
    }

    [Fact]
    public void ASinkOfTheNextRunGetsTheLinesFromBetweenTheRuns()
    {
        Lines lines = new();
        Log log = new(new FakeTime());
        using AppProcess process = CreateProcess(log);
        App first = CreateRun(process, [], log);
        first.Dispose();
        log.Info(Marker);

        using App second = CreateRun(process, [TestRun.CreateGem("Logging", gem => gem.Provides(_ => lines))], log);

        Assert.Contains(Marker, lines.Messages);
    }

    private static AppProcess CreateProcess(Log? log = null) =>
        new(new FakeTime(), _ => { }, log ?? new Log(new FakeTime()));

    // A run as the host starts it, which starts only for a project, over a file system in memory.
    private static App CreateRun(
        AppProcess process,
        IReadOnlyList<RegisteredGem> gems,
        Log? log = null,
        KeptSettings? kept = null
    )
    {
        log ??= new Log(new FakeTime());
        FakeTime time = new();
        Folders folders = TestFolders.Create();
        process.Project = new Project
        {
            Name = "Tests",
            Gems = [],
            Path = "Tests.magic",
        };
        process.Start();

        return new App(
            process,
            kept ?? new KeptSettings(canRestart: true),
            new MemoryFileSystem(),
            folders,
            new FakeTerminal(),
            new Magic.Debugging.Assert(folders, time, log),
            time,
            log,
            gems
        );
    }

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

    private sealed class Lantern
    {
        public int Oil { get; set; }
    }

    [JsonSerializable(typeof(Lantern))]
    [JsonSerializable(typeof(GemsTestsMark))]
    [JsonSerializable(typeof(GemsTestsFlag))]
    private sealed partial class GemsTestsJson : JsonSerializerContext;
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
