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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        Subscription registered = settings.Register(json, Draw, "Rendering", static _ => new DrawSettings()).Registered;
        Change(settings, "Rendering.Resolution", "2560", "1440");
        registered.Dispose();

        (DrawSettings second, Subscription registeredAgain) = settings.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        (DrawSettings made, Subscription registered) = settings.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        settings.Configure("Rendering.Resolution", "1280 720");

        (DrawSettings made, Subscription registered) = settings.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        using Subscription registered = settings
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;

        Result set = Set(settings, "Rendering.Resolution", "wide");

        Assert.Contains("Size", set.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TextThatIsNotTheValueOfThePropertyLeavesTheValue()
    {
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        (DrawSettings made, Subscription registered) = settings.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        using Subscription registered = settings.Register(json, new Clock(3), SettingsTestsJson.Default.Clock, "Clock");

        Result set = Set(settings, "Clock.Hour", "4");

        Assert.False(set.Ok);
    }

    [Fact]
    public void SetOfAPropertyThatRequiresARestartRestartsTheRun()
    {
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        using Subscription registered = settings
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;

        Change(settings, "Rendering.Samples", "8");

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task SavedSettingsOpenWithTheProject()
    {
        MemoryFileSystem files = new();
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);
        using Subscription registered = saving
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;
        Change(saving, "Rendering.Resolution", "1280", "720");
        await SaveAsync(saving);
        Settings opening = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);
        using Subscription registered = saving
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;
        Change(saving, "Rendering.IsWireframe", "true");
        await SaveAsync(saving);
        Settings opening = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log) { Project = CreateProject() };
        Settings saving = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);
        using Subscription registered = saving
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;
        Change(saving, "Rendering.Resolution", "1280", "720");
        await SaveAsync(saving);
        ThrowIfFailed(Reset(saving, "Rendering.Resolution"));
        await SaveAsync(saving);
        Settings opening = new(app, files, TestFolders.Create(), JsonDialect.CreateCore(), canRestart: true, log);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(
            json,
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
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );

        Result saved = await settings.SaveAsync(TestContext.Current.CancellationToken);

        Assert.False(saved.Ok);
    }

    [Fact]
    public void ResetGivesAPropertyItsDefault()
    {
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        (DrawSettings made, Subscription registered) = settings.Register(
            json,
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
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        using Subscription registered = settings
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;

        Result<SettingProperty> found = settings.Find("rendering.resolution");

        Assert.Equal("Rendering.Resolution", found.Value?.Key);
    }

    [Fact]
    public void TheSettingsOfAGemThatEndedAreNotFound()
    {
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        Subscription registered = settings.Register(json, Draw, "Rendering", static _ => new DrawSettings()).Registered;

        registered.Dispose();

        Assert.False(settings.Find("Rendering.Resolution").Ok);
    }

    [Fact]
    public void ASettingThatAnotherPartHasIsNotRegisteredAgain()
    {
        JsonDialect json = CreateDialect();
        Log log = new(new FakeTime());
        using App app = new(new FakeTime(), _ => { }, log);
        Settings settings = new(
            app,
            new MemoryFileSystem(),
            TestFolders.Create(),
            JsonDialect.CreateCore(),
            canRestart: true,
            log
        );
        using Subscription first = settings
            .Register(json, Draw, "Rendering", static _ => new DrawSettings())
            .Registered;
        (WindowSettings second, Subscription registered) = settings.Register(
            json,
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
