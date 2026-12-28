using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// Which files a run reads to know their versions, seen from the loads of the assets.
/// </summary>
/// <remarks>
/// The importer of the tests has a format for the cache, so a file whose version is known is not read at all. The
/// metrics of the run count the reads.
/// </remarks>
public sealed class SourceVersionsTests
{
    private const string File = "Tests/Oak.bark";

    private const string Meta = """{ "id": 7, "type": "Texture" }""";

    private const string Record = "User/Cache/Tests/SourceVersions";

    [Fact]
    public void AFileWithTheSameStampIsNotReadAgain()
    {
        using TestRun run = CreateRun(CreateFiles(), new BarkImporter());
        Result<Texture> held = Load(run);
        using Reads reads = new(run);
        run.Get<Assets>().Reload([File]);

        Load(run);

        Assert.Equal(0, reads.Count);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AFileThatChangedBetweenTwoRunsIsImportedAgain()
    {
        MemoryFileSystem files = CreateFiles();
        using (TestRun first = CreateRun(files, new BarkImporter()))
        {
            Load(first);
        }

        // Text of the same length, so that only the time of the write tells of the change.
        files.WriteText(File, "elm");
        BarkImporter importer = new();
        using TestRun second = CreateRun(files, importer);

        Load(second);

        Assert.Equal(1, importer.Count);
    }

    [Theory]
    [InlineData("""{ "id": 7, "type": "Texture", "usage": "mask" }""", 1)]
    [InlineData(Meta, 2)]
    public void AFileWithNewSettingsOrANewImporterIsImportedAgain(string meta, int importerVersion)
    {
        MemoryFileSystem files = CreateFiles();
        using (TestRun first = CreateRun(files, new BarkImporter()))
        {
            Load(first);
        }

        files.WriteText(File + IndexedFile.Sidecar, meta);
        BarkImporter importer = new() { Version = importerVersion };
        using TestRun second = CreateRun(files, importer);

        Load(second);

        Assert.Equal(1, importer.Count);
    }

    [Fact]
    public void AFileThatARunReadIsNotReadInTheNextRun()
    {
        MemoryFileSystem files = CreateFiles();
        using (TestRun first = CreateRun(files, new BarkImporter()))
        {
            Load(first);
        }

        using TestRun second = CreateRun(files, new BarkImporter());
        using Reads reads = new(second);

        Load(second);

        Assert.Equal(0, reads.Count);
    }

    [Fact]
    public void ARunThatDoesNotEndWellKeepsItsVersionsAfterAShortTime()
    {
        MemoryFileSystem files = CreateFiles();
        using TestRun first = CreateRun(files, new BarkImporter());
        Load(first);

        first.Time.Advance(TimeSpan.FromSeconds(2));

        Assert.True(files.FileExists(Record));
    }

    [Fact]
    public void TheFilesOfADamagedRecordAreReadAgain()
    {
        MemoryFileSystem files = CreateFiles();
        using (TestRun first = CreateRun(files, new BarkImporter()))
        {
            Load(first);
        }

        byte[] record = files.ReadBytes(Record).Value ?? [];
        files.WriteBytes(Record, record[..^1]);
        using TestRun second = CreateRun(files, new BarkImporter());
        using Reads reads = new(second);

        Load(second);

        Assert.Equal(1, reads.Count);
    }

    // A disk whose project holds one file with its sidecar.
    private static MemoryFileSystem CreateFiles()
    {
        MemoryFileSystem files = new();
        files.WriteText(File, "oak");
        files.WriteText(File + IndexedFile.Sidecar, Meta);

        return files;
    }

    private static TestRun CreateRun(MemoryFileSystem files, BarkImporter importer) =>
        new(new TestProject { Files = files }, gem => gem.Provides(_ => importer));

    private static Result<Texture> Load(TestRun run)
    {
        Result<Texture> loaded = run.Wait(
            run.Get<Assets>().LoadAsync(new AssetHandle<Texture>(7), null, CancellationToken.None)
        );

        return loaded.Ok ? loaded : throw new InvalidOperationException(loaded.Error);
    }

    // Counts the files of assets that a run reads.
    private sealed class Reads : IDisposable
    {
        private readonly MeterListener _listener = new();

        private int _count;

        public Reads(TestRun run)
        {
            _listener.InstrumentPublished = (instrument, listening) =>
            {
                if (run.Get<Metrics>().Has(instrument) && instrument.Name == "magic.core.assets.load.duration")
                    listening.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<double>(
                (_, _, tags, _) =>
                {
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag is { Key: Metrics.PhaseTag, Value: "read" })
                            Interlocked.Increment(ref _count);
                    }
                }
            );
            _listener.Start();
        }

        public int Count => Volatile.Read(ref _count);

        public void Dispose() => _listener.Dispose();
    }

    // Makes a texture whose pixels are the bytes of its file, which the cache keeps, and counts the imports.
    private sealed class BarkImporter : IAssetImporter<Texture>, IAssetCacheFormat<Texture>
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public int Version { get; init; } = 1;

        public ImmutableArray<string> Extensions { get; } = [".bark"];

        int IAssetCacheFormat<Texture>.Version => 1;

        public Task<Result<Texture>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        )
        {
            Interlocked.Increment(ref _count);

            return Task.FromResult(Read(file.Bytes.Span));
        }

        public void Write(Texture value, IBufferWriter<byte> bytes) => bytes.Write(value.Pixels.Span);

        public Result<Texture> Read(ReadOnlySpan<byte> bytes) =>
            Result.Success(
                new Texture
                {
                    Width = bytes.Length,
                    Height = 1,
                    Format = TextureFormat.Rgba8Unorm,
                    Pixels = bytes.ToArray(),
                    Levels = [],
                }
            );
    }
}
