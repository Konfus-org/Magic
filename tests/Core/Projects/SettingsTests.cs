using System.Drawing;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Files;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// A gem's settings set by key: the gem runs by them, changed in place, and the gem made again, as after a rebuild,
/// starts with them. Text that is no value, a read-only property and a runtime-only property are kept out.
/// </summary>
public sealed partial class SettingsTests
{
    // The store writes the values of the test's settings through the JSON dialect.
    static SettingsTests() => Json.Register([SettingsTestsJson.Default]);

    private static JsonTypeInfo<DrawSettings> Draw => SettingsTestsJson.Default.DrawSettings;

    [Fact]
    public void SetByKeyHoldsAcrossARegistration()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        (DrawSettings first, Subscription registered) = settings.Register(Draw, "Rendering");

        Assert.True(Set(settings, "Rendering.Resolution", "2560", "1440").Ok);
        Assert.Equal(new Size(2560, 1440), first.Resolution);

        registered.Dispose();
        (DrawSettings second, Subscription registeredAgain) = settings.Register(Draw, "Rendering");
        registeredAgain.Dispose();

        Assert.Equal(new Size(2560, 1440), second.Resolution);
    }

    [Fact]
    public void SetByKeyChangesTheSettingsInPlace()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(Draw, "Rendering");
        using Subscription _ = registered;

        Assert.True(Set(settings, "Rendering.Resolution", "1280", "720").Ok);

        Assert.Equal(new Size(1280, 720), made.Resolution);
    }

    [Fact]
    public void ConfigureBeforeAProjectOpensReachesTheGemMadeLater()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());

        settings.Configure("Rendering.Resolution", "1280 720");

        (DrawSettings made, Subscription registered) = settings.Register(Draw, "Rendering");
        using Subscription _ = registered;
        Assert.Equal(new Size(1280, 720), made.Resolution);
    }

    [Fact]
    public void SetRefusesTextThatIsNotTheValueOfTheProperty()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(Draw, "Rendering");
        using Subscription _ = registered;

        Result set = Set(settings, "Rendering.Resolution", "wide");

        Assert.False(set.Ok);
        Assert.Equal(new Size(1920, 1080), made.Resolution);
    }

    [Fact]
    public void SetRefusesAReadOnlyProperty()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        using Subscription registered = settings.Register(new Clock(3), SettingsTestsJson.Default.Clock, "Clock");

        Result set = Set(settings, "Clock.Hour", "4");

        Assert.False(set.Ok);
    }

    [Fact]
    public void SetOfAPropertyThatRequiresARestartRestartsTheRun()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        using Subscription registered = settings.Register(Draw, "Rendering").Registered;

        Assert.True(Set(settings, "Rendering.Samples", "8").Ok);

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task SavedSettingsOpenWithTheProject()
    {
        MemoryFileSystem files = new();
        using App app = new() { Project = CreateProject() };
        Settings saving = new(app, files);
        using Subscription registered = saving.Register(Draw, "Rendering").Registered;
        Assert.True(Set(saving, "Rendering.Resolution", "1280", "720").Ok);
        Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);

        Settings opening = new(app, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(Draw, "Rendering");
        using Subscription _ = registeredAgain;
        Assert.Equal(new Size(1280, 720), opened.Resolution);
    }

    [Fact]
    public async Task ARuntimeOnlyPropertyIsNotSaved()
    {
        MemoryFileSystem files = new();
        using App app = new() { Project = CreateProject() };
        Settings saving = new(app, files);
        using Subscription registered = saving.Register(Draw, "Rendering").Registered;
        Assert.True(Set(saving, "Rendering.IsWireframe", "true").Ok);
        Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);

        Settings opening = new(app, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(Draw, "Rendering");
        using Subscription _ = registeredAgain;
        Assert.False(opened.IsWireframe);
    }

    [Fact]
    public async Task AValueSetBackToItsDefaultIsNoLongerSaved()
    {
        MemoryFileSystem files = new();
        using App app = new() { Project = CreateProject() };
        Settings saving = new(app, files);
        using Subscription registered = saving.Register(Draw, "Rendering").Registered;
        Assert.True(Set(saving, "Rendering.Resolution", "1280", "720").Ok);
        Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);
        Assert.True(saving.Find("Rendering.Resolution")?.Reset().Ok);
        Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);

        Settings opening = new(app, files);

        (DrawSettings opened, Subscription registeredAgain) = opening.Register(Draw, "Rendering");
        using Subscription _ = registeredAgain;
        Assert.Equal(new Size(1920, 1080), opened.Resolution);
    }

    [Fact]
    public async Task SaveFailsWithNoProject()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());

        Result saved = await settings.SaveAsync(TestContext.Current.CancellationToken);

        Assert.False(saved.Ok);
    }

    [Fact]
    public void ResetGivesAPropertyItsDefault()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        (DrawSettings made, Subscription registered) = settings.Register(Draw, "Rendering");
        using Subscription _ = registered;
        Assert.True(Set(settings, "Rendering.Resolution", "1280", "720").Ok);

        Result reset = settings.Find("Rendering.Resolution")?.Reset() ?? Result.Failure("no such setting.");

        Assert.True(reset.Ok);
        Assert.Equal(new Size(1920, 1080), made.Resolution);
    }

    [Fact]
    public void FindTakesAKeyInAnyCase()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        using Subscription registered = settings.Register(Draw, "Rendering").Registered;

        SettingProperty? found = settings.Find("rendering.resolution");

        Assert.NotNull(found);
    }

    [Fact]
    public void TheSettingsOfAGemThatEndedAreNotFound()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        Subscription registered = settings.Register(Draw, "Rendering").Registered;

        registered.Dispose();

        Assert.Null(settings.Find("Rendering.Resolution"));
    }

    [Fact]
    public void ASettingThatAnotherPartHasIsNotRegisteredAgain()
    {
        using App app = new();
        Settings settings = new(app, new MemoryFileSystem());
        using Subscription first = settings.Register(Draw, "Rendering").Registered;
        (WindowSettings second, Subscription registered) = settings.Register(
            SettingsTestsJson.Default.WindowSettings,
            "Rendering"
        );
        using Subscription _ = registered;

        Assert.True(Set(settings, "Rendering.Resolution", "1280", "720").Ok);

        Assert.Equal(new Size(640, 480), second.Resolution);
    }

    /// <summary>
    /// A project, which the saved settings need: they are kept for one project.
    /// </summary>
    private static Project CreateProject() =>
        new()
        {
            Name = "Tests",
            Gems = [],
            Path = "Tests.magic",
        };

    // Sets the setting of the key from its words, as the console does.
    private static Result Set(Settings settings, string key, params string[] words) =>
        settings.Find(key) is { } property ? property.Set(words) : Result.Failure($"no gem has the setting {key}.");

    private sealed class DrawSettings
    {
        public Size Resolution { get; set; } = new(1920, 1080);

        [Restart]
        public int Samples { get; set; } = 4;

        [NotSaved]
        public bool IsWireframe { get; set; }
    }

    /// <summary>
    /// The settings of another part, with a key that <see cref="DrawSettings"/> has too.
    /// </summary>
    private sealed class WindowSettings
    {
        public Size Resolution { get; set; } = new(640, 480);
    }

    /// <summary>
    /// A part that its gem makes, with a value that only the gem sets.
    /// </summary>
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
