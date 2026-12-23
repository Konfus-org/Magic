using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Ecs.Components;
using Magic.Scripting;
using Magic.Testing;
using Xunit;

namespace Magic.ScriptStreamer.Tests;

/// <summary>
/// The state of a script copy: what a save reads out of it, and what a file or a save sets in it.
/// </summary>
/// <remarks>
/// Each test has a run with a gem that declares the JSON contracts of the scripts of the tests.
/// </remarks>
public sealed partial class ScriptStateTests
{
    [Fact]
    public void ReadGivesAMemberThatAFileCanSetByItsNameInAFile()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Turret { Range = 4 });

        Assert.Equal(4, read.Single(member => member.Key == "range").Value.GetInt32());
    }

    [Fact]
    public void ReadLeavesOutAMemberThatAFileCannotSet()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Turret());

        Assert.DoesNotContain(read, member => member.Key == "shots");
    }

    [Fact]
    public void ReadLeavesOutAMemberWhoseGetterThrows()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Jammed { Range = 4 });

        Assert.Equal("range", Assert.Single(read).Key);
    }

    [Fact]
    public void ReadGivesNothingForAScriptWithNoContract()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Unlisted { Range = 4 });

        Assert.Empty(read);
    }

    [Fact]
    public void ReadGivesWhatTheTableOfTheScriptReads()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();

        List<KeyValuePair<string, JsonElement>> read = state.Read(new Table { Level = 6 });

        Assert.Equal(6, Assert.Single(read).Value.GetInt32());
    }

    [Fact]
    public void SetGivesAMemberTheValueWithItsName()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Turret turret = new();

        state.Set(Values("""{ "range": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetFindsAMemberByItsNameInAnyCase()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Turret turret = new();

        state.Set(Values("""{ "RANGE": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetSetsTheOtherMembersWhenTheScriptHasNoMemberOfOneName()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Turret turret = new();

        state.Set(Values("""{ "armour": 2, "range": 4 }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetLeavesAMemberAsItIsWhenItsValueCannotBeRead()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Turret turret = new() { Range = 4 };

        state.Set(Values("""{ "range": "far" }"""), turret, default);

        Assert.Equal(4, turret.Range);
    }

    [Fact]
    public void SetGivesAReferenceNoValueForANull()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Turret turret = new() { Label = "north" };

        state.Set(Values("""{ "label": null }"""), turret, default);

        Assert.Null(turret.Label);
    }

    [Fact]
    public void SetGivesTheTableOfTheScriptTheValues()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        Table table = new();

        state.Set(Values("""{ "level": 6 }"""), table, default);

        Assert.Equal(6, table.Level);
    }

    [Fact]
    public void WhatReadGivesSetsAnotherCopyToTheSameState()
    {
        using TestRun run = CreateRun();
        ScriptState state = new();
        List<KeyValuePair<string, JsonElement>> read = state.Read(new Turret { Range = 4, Label = "north" });
        Turret copy = new();

        state.Set(ScriptValues.Of(read.ToArray()), copy, default);

        Assert.Equal((4, "north"), (copy.Range, copy.Label));
    }

    private static TestRun CreateRun() => new(gem => gem.Json(ScriptStateTestsJson.Default));

    private static ScriptValues Values(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        return ScriptValues.Of([
            .. document.RootElement.EnumerateObject().Select(member => KeyValuePair.Create(member.Name, member.Value)),
        ]);
    }

    /// <summary>
    /// A script with two members that a file can set, and one that it cannot.
    /// </summary>
    private sealed class Turret : IScript
    {
        public int Range { get; set; }

        public string? Label { get; set; }

        public int Shots { get; }
    }

    /// <summary>
    /// A script with one member that cannot be read.
    /// </summary>
    private sealed class Jammed : IScript
    {
        public int Range { get; set; }

        public int Heat
        {
            get => throw new FormatException($"The heat {field} cannot be read.");
            set;
        }
    }

    /// <summary>
    /// A script that no JSON contract lists.
    /// </summary>
    private sealed class Unlisted : IScript
    {
        public int Range { get; set; }
    }

    /// <summary>
    /// A script that reads and writes its own state.
    /// </summary>
    private sealed class Table : IScript, IScriptPropertyTable
    {
        public int Level { get; set; }

        public IReadOnlyList<KeyValuePair<string, JsonElement>> Read() =>
            [
                KeyValuePair.Create(
                    "level",
                    JsonElement.Parse(Level.ToString(System.Globalization.CultureInfo.InvariantCulture))
                ),
            ];

        public void Write(ScriptValues values) => Level = values.All.Single().Value.GetInt32();
    }

    [JsonSerializable(typeof(Turret))]
    [JsonSerializable(typeof(Jammed))]
    private sealed partial class ScriptStateTestsJson : JsonSerializerContext;
}
