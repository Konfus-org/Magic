using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.SaveFiles.Tests;

/// <summary>
/// The serializer writes a save to bytes and reads it back, and refuses bytes that are not a save.
/// </summary>
public sealed class SaveSerializerTests
{
    [Fact]
    public void ReadGivesTheDomainsThatWereWritten()
    {
        using TestRun run = new();
        SaveSerializer serializer = new(run.Get<JsonDialect>());
        SaveData saved = Create([new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)], isPaused: false);

        Result<SaveData> read = serializer.Read(serializer.Write(saved).Value);

        Assert.Equal(saved.Domains, read.Value?.Domains ?? []);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadGivesThePauseThatWasWritten(bool isPaused)
    {
        using TestRun run = new();
        SaveSerializer serializer = new(run.Get<JsonDialect>());
        SaveData saved = Create([], isPaused);

        Result<SaveData> read = serializer.Read(serializer.Write(saved).Value);

        Assert.Equal(isPaused, read.Value?.Changes.IsPaused);
    }

    [Fact]
    public void ReadFailsForBytesThatAreNotASave()
    {
        using TestRun run = new();
        SaveSerializer serializer = new(run.Get<JsonDialect>());

        Result<SaveData> read = serializer.Read("not a save"u8);

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadFailsForNoBytes()
    {
        using TestRun run = new();
        SaveSerializer serializer = new(run.Get<JsonDialect>());

        Result<SaveData> read = serializer.Read([]);

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadFailsForASaveOfAnotherVersionOfTheFormat()
    {
        using TestRun run = new();
        SaveSerializer serializer = new(run.Get<JsonDialect>());
        byte[] bytes = serializer.Write(Create([], isPaused: false)).Value ?? [];
        bytes[4]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.False(read.Ok);
    }

    [Fact]
    public void AnotherRunReadsTheMaterialsThatWereWritten()
    {
        using TestRun run = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(4) };
        stone.Overrides["tint"] = new MaterialParam { X = 2 };
        MaterialSet materials = run.Get<World>().MaterialSets.Add(default, stone);
        byte[] bytes = Write(run, new Renderer { Materials = materials });
        using TestRun next = new();

        Renderer read = ReadOne<Renderer>(next, bytes);

        Assert.Equal([default, stone], next.Get<World>().MaterialSets.Get(read.Materials));
    }

    [Fact]
    public void AnotherRunReadsTheScriptValuesThatWereWritten()
    {
        using TestRun run = new();
        AssetHandle<Script> glide = new(5);
        AssetHandle<Script> spin = new(6);
        ScriptValueSets sets = run.Get<World>().ScriptValueSets;
        ScriptContainer scripts = default;
        scripts.Add(glide, sets.AddFromFile([KeyValuePair.Create("speed", JsonElement.Parse("2"))]));
        scripts.Add(spin);
        scripts.Keep(spin, sets.Add([KeyValuePair.Create("angle", JsonElement.Parse("7"))]));
        byte[] bytes = Write(run, scripts);
        using TestRun next = new();

        ScriptContainer read = ReadOne<ScriptContainer>(next, bytes);

        ScriptValueSets held = next.Get<World>().ScriptValueSets;
        Assert.Equal(
            [(glide, false, "speed", 2), (spin, true, "angle", 7)],
            new[] { read[0], read[1] }.Select(slot =>
            {
                (string name, JsonElement value) = held.Get(slot.Values).Single();

                return (slot.Script, slot.IsStarted, name, value.GetInt32());
            })
        );
    }

    // The one component of the one entity of a save, as the run reads it.
    private static T ReadOne<T>(TestRun run, byte[] bytes)
        where T : struct, IComponent
    {
        Result<SaveData> read = new SaveSerializer(run.Get<JsonDialect>()).Read(bytes);

        return read.Ok
            ? (T)read.Value.Changes.Made[0].Values.Single()
            : throw new InvalidOperationException($"The save was not read: {read.Error}");
    }

    private static SaveData Create(
        ImmutableArray<AssetHandle<Domain>> domains,
        bool isPaused,
        params ImmutableArray<IReadOnlyDictionary<string, IComponent>> made
    ) =>
        new(
            domains,
            new WorldChanges(
                new Dictionary<string, EntityChange>(),
                new Dictionary<string, IReadOnlyDictionary<string, IComponent>>(),
                [],
                made,
                isPaused,
                TimeScale: 1
            )
        );

    // A save of one entity that no domain placed, with this one component.
    private static byte[] Write(TestRun run, IComponent component)
    {
        SaveData saved = Create(
            [],
            isPaused: false,
            new Dictionary<string, IComponent> { [component.GetType().Name] = component }
        );
        Result<byte[]> written = new SaveSerializer(run.Get<JsonDialect>()).Write(saved);

        return written.Ok
            ? written.Value
            : throw new InvalidOperationException($"The save was not written: {written.Error}");
    }
}
