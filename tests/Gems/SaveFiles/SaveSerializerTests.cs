using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Media;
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
        SaveSerializer serializer = new();
        SaveData saved = Create([new AssetHandle<Domain>(2), new AssetHandle<Domain>(3)], isPaused: false);

        Result<SaveData> read = serializer.Read(serializer.Write(saved).Value);

        Assert.Equal(saved.Domains, read.Value?.Domains ?? []);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadGivesThePauseThatWasWritten(bool isPaused)
    {
        SaveSerializer serializer = new();
        SaveData saved = Create([], isPaused);

        Result<SaveData> read = serializer.Read(serializer.Write(saved).Value);

        Assert.Equal(isPaused, read.Value?.Changes.IsPaused);
    }

    [Fact]
    public void ReadRefusesBytesThatAreNotASave()
    {
        SaveSerializer serializer = new();

        Result<SaveData> read = serializer.Read("not a save"u8);

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadRefusesNoBytes()
    {
        SaveSerializer serializer = new();

        Result<SaveData> read = serializer.Read([]);

        Assert.False(read.Ok);
    }

    [Fact]
    public void ReadRefusesASaveOfAnotherVersionOfTheFormat()
    {
        SaveSerializer serializer = new();
        byte[] bytes = serializer.Write(Create([], isPaused: false)).Value ?? [];
        bytes[4]++;

        Result<SaveData> read = serializer.Read(bytes);

        Assert.False(read.Ok);
    }

    private static SaveData Create(ImmutableArray<AssetHandle<Domain>> domains, bool isPaused) =>
        new(
            domains,
            new WorldChanges(
                new Dictionary<string, EntityChange>(),
                new Dictionary<string, IReadOnlyDictionary<string, IComponent>>(),
                [],
                [],
                isPaused,
                TimeScale: 1
            )
        );
}
