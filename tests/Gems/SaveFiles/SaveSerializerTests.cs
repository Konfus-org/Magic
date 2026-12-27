using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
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
            Create([], isPaused: false, new Dictionary<string, IComponent> { [nameof(Transform)] = lamp })
        );

        Result<SaveData> read = serializer.Read(bytes);

        Assert.Equal(lamp, read.Value?.Changes.Made.Single()[nameof(Transform)]);
    }

    [Fact]
    public void ASaveStartsWithTheMarkOfTheFormatAndItsVersion()
    {
        using TestRun run = new(Registration.Register);
        ISaveSerializer serializer = run.Get<ISaveSerializer>();

        byte[] bytes = Write(serializer, Create([]));

        Assert.Equal("MSAV\u0001\0\0\0"u8, bytes.AsSpan(0, 8));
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

        Assert.Contains("format version 2", read.Error, StringComparison.Ordinal);
    }

    private static SaveData Create(
        ImmutableArray<AssetHandle<Domain>> domains,
        bool isPaused = false,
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

    private static byte[] Write(ISaveSerializer serializer, SaveData saved)
    {
        Result<byte[]> written = serializer.Write(saved);

        return written.Ok
            ? written.Value
            : throw new InvalidOperationException($"The save was not written: {written.Error}");
    }
}
