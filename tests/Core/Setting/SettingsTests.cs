using System.Drawing;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Files;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Setting;

/// <summary>
/// The settings of a gem, which are set by key and saved for the project.
/// </summary>
/// <remarks>
/// The gem runs by its settings, which are changed in place. The gem that is made again, as after a rebuild, starts
/// with them. Text that is no value, a read-only property and a runtime-only property are kept out.
/// </remarks>
public sealed partial class SettingsTests
{
    private static JsonTypeInfo<DrawSettings> Draw => SettingsTestsJson.Default.DrawSettings;

    [Fact]
    public void SetByKeyHoldsAcrossARegistration()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        Subscription registered = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;
        Change(settings, "Rendering.Resolution", "2560", "1440");
        registered.Dispose();

        (DrawSettings second, Subscription registeredAgain) = settings.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registeredAgain;

        Assert.Equal(new Size(2560, 1440), second.Resolution);
    }

    [Fact]
    public void SetByKeyChangesTheSettingsInPlace()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registered;

        Change(settings, "Rendering.Resolution", "1280", "720");

        Assert.Equal(new Size(1280, 720), made.Resolution);
    }

    [Fact]
    public void ConfigureBeforeAProjectOpensReachesTheGemMadeLater()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        KeptSettings kept = new(canRestart: true);
        kept.Configure("Rendering.Resolution", "1280 720");
        Settings settings = CreateSettings(process, log, new MemoryFileSystem(), kept);

        (DrawSettings made, Subscription registered) = settings.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registered;

        Assert.Equal(new Size(1280, 720), made.Resolution);
    }

    [Fact]
    public void SetFailsForTextThatIsNotTheValueOfTheProperty()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        using Subscription registered = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;

        Result set = Set(settings, "Rendering.Resolution", "wide");

        Assert.Contains("Size", set.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TextThatIsNotTheValueOfThePropertyLeavesTheValue()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registered;
        Change(settings, "Rendering.Resolution", "1280", "720");

        Set(settings, "Rendering.Resolution", "wide");

        Assert.Equal(new Size(1280, 720), made.Resolution);
    }

    [Fact]
    public void SetRefusesAReadOnlyProperty()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        using Subscription registered = settings.Register(new Clock(3), SettingsTestsJson.Default.Clock, "Clock");

        Result set = Set(settings, "Clock.Hour", "4");

        Assert.False(set.Ok);
    }

    [Fact]
    public void SetOfAPropertyThatRequiresARestartRestartsTheRun()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        using Subscription registered = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;

        Change(settings, "Rendering.Samples", "8");

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task SavedSettingsOpenWithTheProject()
    {
        MemoryFileSystem files = new();
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = CreateSettings(process, log, files);
        using Subscription registered = saving.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;
        Change(saving, "Rendering.Resolution", "1280", "720");
        await SaveAsync(saving);
        Settings opening = CreateSettings(process, log, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registeredAgain;

        Assert.Equal(new Size(1280, 720), opened.Resolution);
    }

    [Fact]
    public async Task ARuntimeOnlyPropertyIsNotSaved()
    {
        MemoryFileSystem files = new();
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = CreateSettings(process, log, files);
        using Subscription registered = saving.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;
        Change(saving, "Rendering.IsWireframe", "true");
        await SaveAsync(saving);
        Settings opening = CreateSettings(process, log, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registeredAgain;

        Assert.False(opened.IsWireframe);
    }

    [Fact]
    public async Task AValueSetBackToItsDefaultIsNoLongerSaved()
    {
        MemoryFileSystem files = new();
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = CreateSettings(process, log, files);
        using Subscription registered = saving.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;
        Change(saving, "Rendering.Resolution", "1280", "720");
        await SaveAsync(saving);
        ThrowIfFailed(Reset(saving, "Rendering.Resolution"));
        await SaveAsync(saving);
        Settings opening = CreateSettings(process, log, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registeredAgain;

        Assert.Equal(new Size(1920, 1080), opened.Resolution);
    }

    [Fact]
    public async Task SaveFailsWithNoProject()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());

        Result saved = await settings.SaveAsync(TestContext.Current.CancellationToken);

        Assert.False(saved.Ok);
    }

    [Fact]
    public void ResetGivesAPropertyItsDefault()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(
            Draw,
            "Rendering",
            static _ => new DrawSettings()
        );
        using Subscription _ = registered;
        Change(settings, "Rendering.Resolution", "1280", "720");

        ThrowIfFailed(Reset(settings, "Rendering.Resolution"));

        Assert.Equal(new Size(1920, 1080), made.Resolution);
    }

    [Fact]
    public void FindGivesThePropertyOfAKeyInAnyCase()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        using Subscription registered = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;

        Result<SettingProperty> found = settings.Find("rendering.resolution");

        Assert.Equal("Rendering.Resolution", found.Value?.Key);
    }

    [Fact]
    public void TheSettingsOfAGemThatEndedAreNotFound()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        Subscription registered = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;

        registered.Dispose();

        Assert.False(settings.Find("Rendering.Resolution").Ok);
    }

    [Fact]
    public void ASettingThatAnotherPartHasIsNotRegisteredAgain()
    {
        Log log = new(new FakeTime());
        using AppProcess process = new(new FakeTime(), _ => { }, log);
        Settings settings = CreateSettings(process, log, new MemoryFileSystem());
        using Subscription first = settings.Register(Draw, "Rendering", static _ => new DrawSettings()).Registered;
        (WindowSettings second, Subscription registered) = settings.Register(
            SettingsTestsJson.Default.WindowSettings,
            "Rendering",
            static _ => new WindowSettings()
        );
        using Subscription _ = registered;

        Change(settings, "Rendering.Resolution", "1280", "720");

        Assert.Equal(new Size(640, 480), second.Resolution);
    }

    // The dialect of the run whose gem has the settings: the store writes their values with it.
    private static JsonDialect CreateDialect() =>
        new([.. Registration.Core.Given.Contexts, SettingsTestsJson.Default], new HandleRecords());

    // The settings of one run, over what kept holds from the runs before it.
    private static Settings CreateSettings(
        AppProcess process,
        Log log,
        MemoryFileSystem files,
        KeptSettings? kept = null
    ) => new(process, files, TestFolders.Create(), CreateDialect(), kept ?? new KeptSettings(canRestart: true), log);

    // A project, which the saved settings need: they are kept for one project.
    private static Project CreateProject() =>
        new()
        {
            Name = "Tests",
            Gems = [],
            Path = "Tests.magic",
        };

    // Sets the setting of the key from its words, as the CLI does.
    private static Result Set(Settings settings, string key, params string[] words)
    {
        Result<SettingProperty> found = settings.Find(key);

        return found.Ok ? found.Value.Set(words) : found;
    }

    // Sets the setting of the key, and throws when it refuses the words, so that no test goes on with the old value.
    private static void Change(Settings settings, string key, params string[] words) =>
        ThrowIfFailed(Set(settings, key, words));

    private static Result Reset(Settings settings, string key)
    {
        Result<SettingProperty> found = settings.Find(key);

        return found.Ok ? found.Value.Reset() : found;
    }

    private static async Task SaveAsync(Settings settings) =>
        ThrowIfFailed(await settings.SaveAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));

    private static void ThrowIfFailed(Result result)
    {
        if (!result.Ok)
            throw new InvalidOperationException($"The settings refused what the test did: {result.Error}");
    }

    private sealed class DrawSettings
    {
        public Size Resolution { get; set; } = new(1920, 1080);

        [Restart]
        public int Samples { get; set; } = 4;

        [NotSaved]
        public bool IsWireframe { get; set; }
    }

    // The settings of another part, with a key that DrawSettings has too.
    private sealed class WindowSettings
    {
        public Size Resolution { get; set; } = new(640, 480);
    }

    // A part that its gem makes, with a value that only the gem sets.
    private sealed class Clock(int hour)
    {
        public int Hour { get; } = hour;
    }

    [JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(DrawSettings))]
    [JsonSerializable(typeof(Clock))]
    [JsonSerializable(typeof(WindowSettings))]
    private sealed partial class SettingsTestsJson : JsonSerializerContext;
}
