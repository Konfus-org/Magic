using System.Text.Json.Serialization;
using Magic.Gem;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Setting;

/// <summary>
/// One setting of a gem: its value, its default, and what a run keeps of it for the next run.
/// </summary>
public sealed partial class SettingPropertyTests
{
    [Fact]
    public void AGemReadsTheValueThatWasSet()
    {
        using TestRun run = new(RegisterLamp);

        Find(run, "Lamp.Watts").Value = 60;

        Assert.Equal(60, run.Get<Lamp>().Watts);
    }

    [Fact]
    public void SetReadsTheValueFromItsWords()
    {
        using TestRun run = new(RegisterLamp);

        Find(run, "Lamp.Watts").Set(["60"]);

        Assert.Equal(60, run.Get<Lamp>().Watts);
    }

    [Fact]
    public void ResetGivesTheValueThatTheGemMadeTheSettingsWith()
    {
        using TestRun run = new(static gem =>
            gem.Settings(LampJson.Default.Lamp, "Lamp", static _ => new Lamp { Watts = 25 })
        );
        SettingProperty watts = Find(run, "Lamp.Watts");
        watts.Value = 60;

        watts.Reset();

        Assert.Equal(25, watts.Value);
    }

    [Fact]
    public void ResetOfASettingOfAPartOfTheGemFailsWithItsKey()
    {
        using TestRun run = new(RegisterLantern);

        Result reset = Find(run, "Lantern.Oil").Reset();

        Assert.Contains("Lantern.Oil", reset.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueOfAReadOnlySettingThrows()
    {
        using TestRun run = new(RegisterLantern);

        SettingProperty size = Find(run, "Lantern.Size");

        Assert.Throws<InvalidOperationException>(() => size.Value = 5);
    }

    [Fact]
    public void AResetOfAReadOnlySettingFailsWithItsKey()
    {
        using TestRun run = new(RegisterLantern);

        Result reset = Find(run, "Lantern.Size").Reset();

        Assert.Contains("Lantern.Size", reset.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void ANewValueOfASettingThatRequiresARestartEndsTheRun(int bulbs, bool isEnded)
    {
        using TestRun run = new(RegisterLamp);

        Find(run, "Lamp.Bulbs").Value = bulbs;

        Assert.Equal(isEnded, run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ASavedSettingIsSetInTheNextRun()
    {
        MemoryFileSystem files = new();
        using (TestRun first = new(new TestProject { Files = files }, RegisterLamp))
        {
            Find(first, "Lamp.Watts").Value = 60;
            Save(first);
        }

        using TestRun second = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Equal(60, second.Get<Lamp>().Watts);
    }

    [Fact]
    public void ASettingThatWasSetToNoValueIsRestoredWithNone()
    {
        MemoryFileSystem files = new();
        using (TestRun first = new(new TestProject { Files = files }, RegisterLamp))
        {
            Find(first, "Lamp.Shade").Value = null;
            Save(first);
        }

        using TestRun second = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Null(second.Get<Lamp>().Shade);
    }

    [Fact]
    public void ASettingOfAPartOfTheGemIsNotSaved()
    {
        MemoryFileSystem files = new();
        using (TestRun first = new(new TestProject { Files = files }, RegisterLantern))
        {
            Find(first, "Lantern.Oil").Value = 60;
            Save(first);
        }

        using TestRun second = new(new TestProject { Files = files }, RegisterLantern);

        Assert.Equal(7, second.Get<Lantern>().Oil);
    }

    [Fact]
    public void ASavedValueThatIsNoValueOfTheSettingIsReportedWithItsKey()
    {
        MemoryFileSystem files = new();
        files.WriteText(GetFile(), """{ "Lamp.Watts": "bright" }""");

        using TestRun run = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Contains("Lamp.Watts", Assert.Single(run.Logged.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void ASavedSettingThatNoGemHasNowDoesNotStopTheOthers()
    {
        MemoryFileSystem files = new();
        files.WriteText(GetFile(), """{ "Lamp.Oil": 7, "Lamp.Watts": 60 }""");

        using TestRun run = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Equal(60, run.Get<Lamp>().Watts);
    }

    [Fact]
    public void ASavedSettingOfAGemThatIsNotInARunIsKeptForTheRunAfterIt()
    {
        MemoryFileSystem files = new();
        files.WriteText(GetFile(), """{ "Lamp.Watts": 60 }""");
        using (TestRun without = new(new TestProject { Files = files }, RegisterLantern))
        {
            Save(without);
        }

        using TestRun with = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Equal(60, with.Get<Lamp>().Watts);
    }

    [Fact]
    public void AFileOfSettingsThatDoesNotReadIsReportedWithItsPath()
    {
        MemoryFileSystem files = new();
        files.WriteText(GetFile(), "{ no settings");

        using TestRun run = new(new TestProject { Files = files }, RegisterLamp);

        Assert.Contains(GetFile(), Assert.Single(run.Logged.Warnings), StringComparison.Ordinal);
    }

    private static void RegisterLamp(GemRegistration gem) => gem.Settings(LampJson.Default.Lamp, "Lamp");

    private static void RegisterLantern(GemRegistration gem) =>
        gem.Provides(static _ => new Lantern { Oil = 7 })
            .Settings(static services => services.Get<Lantern>(), LampJson.Default.Lantern, "Lantern");

    private static string GetFile() => TestFolders.Create().RelativeToUser(TestRun.ProjectFolder, "Settings.json");

    private static SettingProperty Find(TestRun run, string key) =>
        run.Get<Settings>().Find(key).Value ?? throw new InvalidOperationException($"No setting has the key {key}.");

    private static void Save(TestRun run)
    {
        Result saved = run.Wait(run.Get<Settings>().SaveAsync(CancellationToken.None));
        if (!saved.Ok)
            throw new InvalidOperationException($"The settings were not saved: {saved.Error}");
    }

    private sealed class Lamp
    {
        public int Watts { get; set; } = 40;

        [Restart]
        public int Bulbs { get; set; } = 4;

        public string? Shade { get; set; } = "linen";
    }

    // A part that its gem makes, with a value that a user changes and one that nothing changes.
    private sealed class Lantern
    {
        public int Oil { get; set; }

        public int Size => Oil * 2;
    }

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Lamp))]
    [JsonSerializable(typeof(Lantern))]
    private sealed partial class LampJson : JsonSerializerContext;
}
