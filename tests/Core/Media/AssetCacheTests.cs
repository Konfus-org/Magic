using System.Buffers;
using System.Text;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// What a run keeps of its assets for the next runs.
/// </summary>
public sealed class AssetCacheTests
{
    private const string UserEntry = "User/Cache/Tests/String/7";

    [Fact]
    public void AnEntryIsReadAsItWasWritten()
    {
        using TestRun run = new();
        Write(run, 7, version: 3, "oak", new TextFormat());

        Result<string> read = Read(run, 7, version: 3, new TextFormat());

        Assert.Equal("oak", read.Value);
    }

    [Theory]
    [InlineData(4, 1)]
    [InlineData(3, 2)]
    public void AnEntryOfAnotherVersionOfTheAssetOrTheFormatIsNotRead(ulong version, int format)
    {
        using TestRun run = new();
        Write(run, 7, version: 3, "oak", new TextFormat { Version = 1 });

        Result<string> read = Read(run, 7, version, new TextFormat { Version = format });

        Assert.False(read.Ok);
    }

    [Fact]
    public void AnEntryOfTheProjectIsReadBeforeTheEntryOfTheUser()
    {
        using TestRun run = new();
        Write(run, 7, version: 3, "oak", new TextFormat());
        run.Files.Copy(UserEntry, "Tests/Cache/String/7");
        Write(run, 7, version: 3, "pine", new TextFormat());

        Result<string> read = Read(run, 7, version: 3, new TextFormat());

        Assert.Equal("oak", read.Value);
    }

    [Fact]
    public void AReadMarksTheEntryOfTheUserAsUsed()
    {
        using TestRun run = new();
        Write(run, 7, version: 3, "oak", new TextFormat());
        long before = run.Files.ReadStamp(UserEntry).Value.Ticks;

        Read(run, 7, version: 3, new TextFormat());

        Assert.True(run.Files.ReadStamp(UserEntry).Value.Ticks > before);
    }

    [Fact]
    public void AnEntryThatItsFormatDoesNotReadFailsWithTheReason()
    {
        using TestRun run = new();
        Write(run, 7, version: 3, "oak", new TextFormat());

        Result<string> read = Read(run, 7, version: 3, new ThrowingFormat());

        Assert.Contains("no ink", read.Error, StringComparison.Ordinal);
    }

    private static void Write(TestRun run, ulong key, ulong version, string value, IAssetCacheFormat<string> format) =>
        run.Wait(WriteAsync(run.Get<AssetCache>(), key, version, value, format));

    private static async Task<bool> WriteAsync(
        AssetCache cache,
        ulong key,
        ulong version,
        string value,
        IAssetCacheFormat<string> format
    )
    {
        await cache.WriteAsync(key, version, value, format, CancellationToken.None).ConfigureAwait(false);

        return true;
    }

    private static Result<string> Read(TestRun run, ulong key, ulong version, IAssetCacheFormat<string> format) =>
        run.Wait(run.Get<AssetCache>().ReadAsync(key, version, format, CancellationToken.None));

    private sealed class TextFormat : IAssetCacheFormat<string>
    {
        public int Version { get; init; } = 1;

        public void Write(string value, IBufferWriter<byte> bytes) => bytes.Write(Encoding.UTF8.GetBytes(value));

        public Result<string> Read(ReadOnlySpan<byte> bytes) => Result.Success(Encoding.UTF8.GetString(bytes));
    }

    private sealed class ThrowingFormat : IAssetCacheFormat<string>
    {
        public int Version => 1;

        public void Write(string value, IBufferWriter<byte> bytes) { }

        public Result<string> Read(ReadOnlySpan<byte> bytes) => throw new InvalidOperationException("no ink");
    }
}
