using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.SaveFiles.Tests;

/// <summary>
/// The serializer writes a save to bytes and reads it back, and refuses bytes that are not a save.
/// </summary>
/// <remarks>
/// A save that other code wrote is text here: its components have the fields and the types that the code had then.
/// </remarks>
public sealed class SaveSerializerTests
{
    // A component that fits, in the JSON of an entity.
    private const string Tagged = """ { "id": 7017, "values": [] } """;

    [Fact]
    public void ReadGivesTheDomainsThatWereWritten()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = Write(serializer, Create([new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)]));

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)], read.Value?.Domains ?? []);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadGivesThePauseThatWasWritten(bool isPaused)
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = Write(serializer, Create([], isPaused));

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(isPaused, read.Value?.Changes.IsPaused);
    }

    [Fact]
    public void ReadGivesTheComponentsThatWereWritten()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        Transform lamp = new() { Position = new Vector3(1, 2, 3) };
        byte[] bytes = Write(
            serializer,
            Create([], isPaused: false, new Dictionary<Type, IComponent> { [typeof(Transform)] = lamp })
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(lamp, read.Value?.Changes.Made.Single()[typeof(Transform)]);
    }

    [Fact]
    public void ASaveStartsWithTheMarkOfTheFormatAndItsVersion()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();

        byte[] bytes = Write(serializer, Create([]));

        Assert.Equal("MSAV\u0002\0\0\0"u8, bytes.AsSpan(0, 8));
    }

    [Fact]
    public void ReadFailsForBytesWithoutTheMarkOfTheFormat()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = Write(serializer, Create([]));
        bytes[0]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Contains("header", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFailsForFewerBytesThanAHeader()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();

        Result<SaveData> read = serializer.Read("MSAV"u8);

        Assert.Contains("header", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFailsForASaveOfAnotherVersionOfTheFormat()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = Write(serializer, Create([]));
        bytes[4]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Contains("format version 3", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldThatTheSaveLacksReadsWithItsDefault()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = CreateBytes(made: """[ { "id": 7007, "values": { "range": 3 } } ]""");

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(new PointLight { Range = 3 }, read.Value?.Changes.Made.Single()[typeof(PointLight)]);
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitLeavesTheOthersOfItsEntity(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = CreateBytes(made: $$"""[ {{CreateMisfit(type, values)}}, {{Tagged}} ]""");

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([typeof(Tags)], read.Value?.Changes.Made.Single().Keys ?? []);
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitLeavesTheOtherEntities(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = CreateBytes(
            made: $$"""[ {{CreateMisfit(type, values)}} ], [ { "id": 7007, "values": { "range": 7 } } ]"""
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(new PointLight { Range = 7 }, read.Value?.Changes.Made.Last()[typeof(PointLight)]);
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitIsOneErrorWithItsNameForAllItsEntities(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        string misfit = CreateMisfit(type, values);
        byte[] bytes = CreateBytes(made: $$"""[ {{misfit}} ], [ {{misfit}} ]""");

        serializer.Read(bytes);

        // A type that no gem declares has no name any more, so the error has its id.
        string named = type == nameof(PointLight) ? type : "component 1";
        Assert.Contains(named, Assert.Single(run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AChangedComponentThatDoesNotFitLeavesTheOtherChangesOfItsEntity()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = CreateBytes(
            changed: $$"""
            "Lamp": { "set": [ {{CreateMisfit("RemovedType", "{}")}}, {{Tagged}} ], "removed": [7014] }
            """
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([typeof(Tags)], read.Value?.Changes.Changed["Lamp"].Set.Keys ?? []);
    }

    [Fact]
    public void AnAddedComponentThatDoesNotFitLeavesTheOthersOfItsEntity()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();
        byte[] bytes = CreateBytes(added: $$""" "Lamp": [ {{CreateMisfit("RemovedType", "{}")}}, {{Tagged}} ] """);

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([typeof(Tags)], read.Value?.Changes.Added["Lamp"].Keys ?? []);
    }

    private static string CreateMisfit(string type, string values) =>
        $$""" { "id": {{(type == nameof(PointLight) ? 7007 : 1)}}, "values": {{values}} } """;

    // A save of format version 2 with the JSON of its entities: those with no owner, and the changed and the added by
    // their keys.
    private static byte[] CreateBytes(string made = "", string changed = "", string added = "") =>
        [
            .. "MSAV\u0002\0\0\0"u8,
            .. Encoding.UTF8.GetBytes(
                $$"""
                {
                    "domains": [],
                    "changes": {
                        "changed": { {{changed}} },
                        "added": { {{added}} },
                        "gone": [],
                        "made": [{{made}}],
                        "isPaused": false,
                        "timeScale": 1
                    }
                }
                """
            ),
        ];

    private static SaveData Create(
        ImmutableArray<AssetHandle<Domain>> domains,
        bool isPaused = false,
        params ImmutableArray<IReadOnlyDictionary<Type, IComponent>> made
    ) =>
        new(
            domains,
            new WorldChanges(
                new Dictionary<string, EntityChange>(),
                new Dictionary<string, IReadOnlyDictionary<Type, IComponent>>(),
                [],
                made,
                isPaused,
                TimeScale: 1
            )
        );

    private static byte[] Write(ISaveSerializer serializer, SaveData saved)
    {
        Result<byte[]> written = serializer.Write(saved);

        return written.Ok
            ? written.Value
            : throw new InvalidOperationException($"The save was not written: {written.Error}");
    }
}
