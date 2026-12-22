using System.Drawing;
using System.Text.Json.Serialization;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// A gem's settings set by key: the gem runs by them, changed in place, and the gem made again, as after a rebuild,
/// starts with them. Text that is no value, a read-only property and a runtime-only property are kept out.
/// </summary>
public sealed partial class SettingsTests
{
    private static readonly SettingsKeys _drawKeys = new("Rendering")
    {
        Restart = [nameof(DrawSettings.Samples)],
        NotSaved = [nameof(DrawSettings.IsWireframe)],
    };

    // The store reads the members of the test's settings from their JSON contracts.
    static SettingsTests() => Json.Register(SettingsTestsJson.Default);

    [Fact]
    public void SetByKeyHoldsAcrossARegistration()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());
        EntryPoint first = new(new DrawSettings());
        Subscription registered = settings.Register(first.Settings, _drawKeys);

        Assert.True(settings.Set("Rendering.Resolution", ["2560", "1440"]).Ok);
        Assert.Equal(new Size(2560, 1440), first.Settings.Resolution);

        registered.Dispose();
        EntryPoint second = new(settings.Get<DrawSettings>(_drawKeys));
        settings.Register(second.Settings, _drawKeys).Dispose();

        Assert.Equal(new Size(2560, 1440), second.Settings.Resolution);
    }

    [Fact]
    public void SetByKeyChangesTheSettingsInPlace()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());
        EntryPoint gem = new(settings.Get<DrawSettings>(_drawKeys));
        using Subscription registered = settings.Register(gem.Settings, _drawKeys);

        Assert.True(settings.Set("Rendering.Resolution", ["1280", "720"]).Ok);

        Assert.Equal(new Size(1280, 720), gem.Settings.Resolution);
        Assert.Same(gem.Settings, settings.Get<DrawSettings>(_drawKeys));
    }

    [Fact]
    public void ConfigureBeforeAProjectOpensReachesTheGemMadeLater()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());

        settings.Configure("Rendering.Resolution", "1280 720");

        Assert.Equal(new Size(1280, 720), settings.Get<DrawSettings>(_drawKeys).Resolution);
    }

    [Fact]
    public void SetRefusesTextThatIsNotTheValueOfTheProperty()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());
        EntryPoint gem = new(settings.Get<DrawSettings>(_drawKeys));
        using Subscription registered = settings.Register(gem.Settings, _drawKeys);

        Result set = settings.Set("Rendering.Resolution", ["wide"]);

        Assert.False(set.Ok);
        Assert.Equal(new Size(1920, 1080), gem.Settings.Resolution);
    }

    [Fact]
    public void SetRefusesAReadOnlyProperty()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());
        using Subscription registered = settings.Register(new Clock(3), new SettingsKeys("Clock"));

        Result set = settings.Set("Clock.Hour", ["4"]);

        Assert.False(set.Ok);
    }

    [Fact]
    public void SetOfAPropertyThatRequiresARestartRestartsTheRun()
    {
        using App app = new();
        Settings settings = new(app, new FileSystem());
        using Subscription registered = settings.Register(settings.Get<DrawSettings>(_drawKeys), _drawKeys);

        Assert.True(settings.Set("Rendering.Samples", ["8"]).Ok);

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task SavedSettingsOpenWithTheProject()
    {
        // A project of its own, whose folder under the user's local application data goes when the test ends.
        FileSystem files = new();
        Project project = CreateProject();
        using App app = new() { Project = project };
        try
        {
            Settings saving = new(app, files);
            using Subscription registered = saving.Register(saving.Get<DrawSettings>(_drawKeys), _drawKeys);
            Assert.True(saving.Set("Rendering.Resolution", ["1280", "720"]).Ok);
            Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);

            Settings opening = new(app, files);

            Assert.Equal(new Size(1280, 720), opening.Get<DrawSettings>(_drawKeys).Resolution);
        }
        finally
        {
            files.Delete(UserFolders.GetProjectFolder(project), recursive: true);
        }
    }

    [Fact]
    public async Task ARuntimeOnlyPropertyIsNotSaved()
    {
        FileSystem files = new();
        Project project = CreateProject();
        using App app = new() { Project = project };
        try
        {
            Settings saving = new(app, files);
            using Subscription registered = saving.Register(saving.Get<DrawSettings>(_drawKeys), _drawKeys);
            Assert.True(saving.Set("Rendering.IsWireframe", ["true"]).Ok);
            Assert.True((await saving.SaveAsync(TestContext.Current.CancellationToken)).Ok);

            Settings opening = new(app, files);

            Assert.False(opening.Get<DrawSettings>(_drawKeys).IsWireframe);
        }
        finally
        {
            files.Delete(UserFolders.GetProjectFolder(project), recursive: true);
        }
    }

    /// <summary>
    /// A project of its own name, so that its folder under the user's local application data is the test's alone.
    /// </summary>
    private static Project CreateProject()
    {
        string name = $"Magic.Tests.{Guid.NewGuid():N}";

        return new Project
        {
            Name = name,
            Gems = [],
            Path = $"{name}.magic",
        };
    }

    private sealed class DrawSettings : ISettings
    {
        public Size Resolution { get; set; } = new(1920, 1080);

        public int Samples { get; set; } = 4;

        public bool IsWireframe { get; set; }
    }

    /// <summary>
    /// A part that its gem makes, with a value that only the gem sets.
    /// </summary>
    private sealed class Clock(int hour) : ISettings
    {
        public int Hour { get; } = hour;
    }

    private sealed class EntryPoint(DrawSettings settings) : IGem
    {
        public DrawSettings Settings { get; } = settings;
    }

    [JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(DrawSettings))]
    [JsonSerializable(typeof(Clock))]
    private sealed partial class SettingsTestsJson : JsonSerializerContext;
}
