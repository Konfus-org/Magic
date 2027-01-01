using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.WorldPersistence.Tests;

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
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = Write(serializer, Create([new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)]));

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(
            [new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)],
            read.Value?.Domains.Select(static domain => domain.Asset) ?? []
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadGivesThePauseThatWasWritten(bool isPaused)
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = Write(serializer, Create([], isPaused));

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(isPaused, read.Value?.IsPaused);
    }

    [Fact]
    public void ReadGivesTheComponentsThatWereWritten()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        Transform lamp = new() { Position = new Vector3(1, 2, 3) };
        byte[] bytes = Write(serializer, Create([], isPaused: false, new EntityComponentCollection([lamp])));

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([lamp], read.Value?.Made.Single());
    }

    [Fact]
    public void ASaveStartsWithTheMarkOfTheFormatAndItsVersion()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();

        byte[] bytes = Write(serializer, Create([]));

        Assert.Equal("MSAV\u0004\0\0\0"u8, bytes.AsSpan(0, 8));
    }

    [Fact]
    public void ReadFailsForBytesWithoutTheMarkOfTheFormat()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = Write(serializer, Create([]));
        bytes[0]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Contains("header", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFailsForFewerBytesThanAHeader()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();

        Result<SaveData> read = serializer.Read("MSAV"u8);

        Assert.Contains("header", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFailsForASaveOfAnotherVersionOfTheFormat()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = Write(serializer, Create([]));
        bytes[4]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Contains("format version 5", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldThatTheSaveLacksReadsWithItsDefault()
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = CreateBytes(made: """[ { "id": 7007, "values": { "range": 3 } } ]""");

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([new PointLight { Range = 3 }], read.Value?.Made.Single());
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitLeavesTheOthersOfItsEntity(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = CreateBytes(made: $$"""[ {{CreateMisfit(type, values)}}, {{Tagged}} ]""");

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([typeof(Tags)], read.Value?.Made.Single().Types ?? []);
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitLeavesTheOtherEntities(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = CreateBytes(
            made: $$"""[ {{CreateMisfit(type, values)}} ], [ { "id": 7007, "values": { "range": 7 } } ]"""
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([new PointLight { Range = 7 }], read.Value?.Made.Last());
    }

    [Theory]
    [InlineData("PointLight", """{ "range": 3, "removedField": 1 }""")]
    [InlineData("PointLight", """{ "range": "retyped" }""")]
    [InlineData("RemovedType", """{ "range": 3 }""")]
    public void AComponentThatDoesNotFitIsOneErrorWithItsNameForAllItsEntities(string type, string values)
    {
        using TestRun run = new(Registration.Register);
        SaveSerializer serializer = run.Get<SaveSerializer>();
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
        SaveSerializer serializer = run.Get<SaveSerializer>();
        byte[] bytes = CreateBytes(
            changed: $$"""
            "0": { "set": [ {{CreateMisfit("RemovedType", "{}")}}, {{Tagged}} ], "removed": [7014] }
            """
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal([typeof(Tags)], read.Value?.Domains.Single().Changed[0].Set.Types ?? []);
    }

    private static string CreateMisfit(string type, string values) =>
        $$""" { "id": {{(type == nameof(PointLight) ? 7007 : 1)}}, "values": {{values}} } """;

    // A save of format version 4 with the JSON of its entities: those of no domain, and the changed ones of one
    // domain by their places.
    private static byte[] CreateBytes(string made = "", string changed = "") =>
        [
            .. "MSAV\u0004\0\0\0"u8,
            .. Encoding.UTF8.GetBytes(
                $$"""
                {
                    "realm": { "id": 0 },
                    "domains": [
                        {
                            "asset": { "id": 2 },
                            "position": { "x": 0, "y": 0, "z": 0 },
                            "changed": { {{changed}} },
                            "gone": []
                        }
                    ],
                    "made": [{{made}}],
                    "isPaused": false,
                    "timeScale": 1
                }
                """
            ),
        ];

    private static SaveData Create(
        ImmutableArray<AssetHandle<Domain>> domains,
        bool isPaused = false,
        params ImmutableArray<EntityComponentCollection> made
    ) =>
        new(
            AssetHandle<Realm>.None,
            [
                .. domains.Select(static domain => new SavedDomain(
                    domain,
                    Vector3.Zero,
                    new Dictionary<int, EntityChange>(),
                    []
                )),
            ],
            made,
            isPaused,
            TimeScale: 1
        );

    private static byte[] Write(SaveSerializer serializer, SaveData saved)
    {
        Result<byte[]> written = serializer.Write(saved);

        return written.Ok
            ? written.Value
            : throw new InvalidOperationException($"The save was not written: {written.Error}");
    }
}
