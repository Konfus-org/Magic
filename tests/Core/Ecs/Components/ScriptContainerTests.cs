using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The scripts of an entity: each script one time, in a small number of slots.
/// </summary>
public sealed class ScriptContainerTests
{
    [Fact]
    public void AddKeepsTheScript()
    {
        ScriptContainer scripts = default;

        scripts.Add(new AssetHandle<Script>(3));

        Assert.True(scripts.Has(new AssetHandle<Script>(3)));
    }

    [Fact]
    public void AddRefusesTheNoneHandle()
    {
        ScriptContainer scripts = default;

        bool added = scripts.Add(AssetHandle<Script>.None);

        Assert.False(added);
    }

    [Fact]
    public void AddRefusesAScriptThatIsHeld()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        bool added = scripts.Add(new AssetHandle<Script>(3));

        Assert.False(added);
    }

    [Fact]
    public void AddRefusesAScriptWhenEachSlotIsTaken()
    {
        ScriptContainer scripts = default;
        for (ulong id = 1; id <= ScriptContainer.Capacity; id++)
        {
            scripts.Add(new AssetHandle<Script>(id));
        }

        bool added = scripts.Add(new AssetHandle<Script>(ScriptContainer.Capacity + 1));

        Assert.False(added);
    }

    [Fact]
    public void RemoveFreesTheSlotOfTheScript()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        scripts.Remove(new AssetHandle<Script>(3));

        Assert.False(scripts.Has(new AssetHandle<Script>(3)));
    }

    [Fact]
    public void RemoveIsFalseForAScriptThatIsNotHeld()
    {
        ScriptContainer scripts = default;

        bool removed = scripts.Remove(new AssetHandle<Script>(3));

        Assert.False(removed);
    }

    [Fact]
    public void KeepMarksTheScriptAsStarted()
    {
        ScriptValueSets sets = new();
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        scripts.Keep(
            new AssetHandle<Script>(3),
            sets.AddState([KeyValuePair.Create("health", JsonElement.Parse("2"))])
        );

        Assert.True(scripts[0].Started);
    }

    [Fact]
    public void KeepPutsTheStateInTheSlotOfTheScript()
    {
        ScriptValueSets sets = new();
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        scripts.Keep(
            new AssetHandle<Script>(3),
            sets.AddState([KeyValuePair.Create("health", JsonElement.Parse("2"))])
        );

        Assert.Equal("health", Assert.Single(sets.Get(scripts[0].Values)).Key);
    }

    [Fact]
    public void KeepIsFalseForAScriptThatIsNotHeld()
    {
        ScriptContainer scripts = default;

        bool kept = scripts.Keep(new AssetHandle<Script>(3), ScriptValues.None);

        Assert.False(kept);
    }

    [Fact]
    public void ContainersWithTheSameScriptsAreEqual()
    {
        ScriptContainer first = default;
        first.Add(new AssetHandle<Script>(3));
        ScriptContainer second = default;
        second.Add(new AssetHandle<Script>(3));

        Assert.Equal(first, second);
    }
}
