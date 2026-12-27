using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Files;
using Magic.Scripting;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.ScriptStreamer.Tests;

/// <summary>
/// The state of a script copy: what a save reads out of it, and what a file or a save sets in it.
/// </summary>
/// <remarks>
/// Each test has a run with a gem that declares the JSON types of the scripts of the tests.
/// </remarks>
public sealed partial class ScriptStateTests
{
    [Fact]
    public void ReadGivesAMemberThatAFileCanSetByItsNameInAFile()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Turret { Range = 4 });

        Assert.Equal(4, read.Single(member => member.Key == "range").Value.GetInt32());
    }

    [Fact]
    public void ReadLeavesOutAMemberThatAFileCannotSet()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Turret());

        Assert.DoesNotContain(read, member => member.Key == "shots");
    }

    [Fact]
    public void ReadLeavesOutAMemberWhoseGetterThrows()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Jammed { Range = 4 });

        Assert.Equal("range", Assert.Single(read).Key);
    }

    [Fact]
    public void ReadGivesNothingForAScriptWithNoJsonType()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Unlisted { Range = 4 });

        Assert.Empty(read);
    }

    [Fact]
    public void SetGivesAMemberTheValueWithItsName()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Turret turret = new();

        state.Set(ParseValues("""{ "range": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetFindsAMemberByItsNameInAnyCase()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Turret turret = new();

        state.Set(ParseValues("""{ "RANGE": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetSetsTheOtherMembersWhenTheScriptHasNoMemberOfOneName()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Turret turret = new();

        state.Set(ParseValues("""{ "armor": 2, "range": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetLeavesAMemberAsItIsWhenItsValueCannotBeRead()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Turret turret = new() { Range = 4 };

        state.Set(ParseValues("""{ "range": "far" }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetGivesAReferenceNoValueForANull()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Turret turret = new() { Label = "north" };

        state.Set(ParseValues("""{ "label": null }"""), turret, default);

        Assert.Null(turret.Label);
    }

    [Fact]
    public void AValueThatTheScriptHasNoMemberForIsLoggedOneTime()
    {
        using TestRun run = CreateRun();
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        state.Set(ParseValues("""{ "armor": 2 }"""), new Turret(), default);

        state.Set(ParseValues("""{ "armor": 2 }"""), new Turret(), default);

        Assert.Single(lines.Messages, line => line.Contains("no settable armor", StringComparison.Ordinal));
    }

    [Fact]
    public void AValueThatCannotBeReadIsLoggedOneTime()
    {
        using TestRun run = CreateRun();
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        state.Set(ParseValues("""{ "range": "far" }"""), new Turret(), default);

        state.Set(ParseValues("""{ "range": "far" }"""), new Turret(), default);

        Assert.Single(lines.Messages, line => line.Contains("range was not read", StringComparison.Ordinal));
    }

    [Fact]
    public void SetGivesAScriptThatTakesAPartTheValuesOfItsMembers()
    {
        using TestRun run = CreateRun();
        ScriptState state = new(run.Get<JsonDialect>(), run.Get<Log>());
        Radar radar = new(run.Get<Log>());

        state.Set(ParseValues("""{ "range": 4 }"""), radar, default);

        Assert.Equal(4, radar.Range);
    }

    private static TestRun CreateRun() => new(gem => gem.Json(ScriptStateTestsJson.Default));

    private static List<KeyValuePair<string, JsonElement>> ParseValues(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        // A clone outlives the document.
        return
        [
            .. document
                .RootElement.EnumerateObject()
                .Select(member => KeyValuePair.Create(member.Name, member.Value.Clone())),
        ];
    }

    // A script with two members that a file can set, and one that it cannot.
    private sealed class Turret : IScript
    {
        public int Range { get; set; }

        public string? Label { get; set; }

        public int Shots { get; }
    }

    // A script with one member that cannot be read.
    private sealed class Jammed : IScript
    {
        public int Range { get; set; }

        public int Heat
        {
            get => throw new FormatException($"The heat {field} cannot be read.");
            set;
        }
    }

    // A script that takes a part, which JSON cannot give it.
    private sealed class Radar : IScript
    {
        private readonly Log _log;

        internal Radar(Log log) => _log = log;

        public int Range { get; set; }

        public void Stop() => _log.Info("The radar stops.");
    }

    // A script that no JSON context lists.
    private sealed class Unlisted : IScript
    {
        public int Range { get; set; }
    }

    [JsonSerializable(typeof(Turret))]
    [JsonSerializable(typeof(Jammed))]
    [JsonSerializable(typeof(Radar))]
    private sealed partial class ScriptStateTestsJson : JsonSerializerContext;
}
