using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.Tests.Media;

/// <summary>
/// The assets of a run, from the load of a file to the end of the run.
/// </summary>
/// <remarks>
/// The tests check how a file loads, how a change on disk makes an asset again, what a change does to the assets that
/// depend on it, and what ends with the run. Each test has its own asset types, a note and a page, with importers that
/// count their imports. The files are in a file system in memory.
/// </remarks>
public sealed class AssetsTests
{
    [Fact]
    public async Task ALoadGivesTheAssetOfTheFile()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.Equal("ink", loaded.Value?.Text);
    }

    [Fact]
    public async Task ASecondLoadOfAHeldAssetGivesTheSameAsset()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        Result<Note> first = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Result<Note> second = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.Same(first.Value, second.Value);
    }

    [Fact]
    public async Task TwoLoadsAtTheSameTimeImportTheFileOneTime()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");

        Result<Note>[] loaded = await Task.WhenAll(
            library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken),
            library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken)
        );

        Assert.Equal(1, library.Notes.Count);
        GC.KeepAlive(loaded);
    }

    [Fact]
    public async Task ALoadFailsWhenTheImporterFails()
    {
        using Library library = new();
        library.Notes.Fails = true;
        AssetHandle<Note> note = library.Write<Note>("Torn.note", 1, "ink");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
    }

    [Fact]
    public async Task ALoadFailsWhenTheImporterThrows()
    {
        using Library library = new();
        library.Notes.Throws = true;
        AssetHandle<Note> note = library.Write<Note>("Torn.note", 1, "ink");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
    }

    [Fact]
    public async Task ALoadFailsForAFileOfAnotherType()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");

        Result<Page> loaded = await library.Assets.LoadAsync(
            new AssetHandle<Page>(note.Id),
            null,
            TestContext.Current.CancellationToken
        );

        Assert.False(loaded.Ok);
    }

    [Fact]
    public async Task ALoadFailsWhenNoImporterReadsTheFile()
    {
        using Library library = new();
        AssetHandle<Page> page = library.Write<Page>("First.page", 1, "paper");

        Result<Page> loaded = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
    }

    [Fact]
    public async Task ALoadOfTheNoneHandleFails()
    {
        using Library library = new();

        Result<Note> loaded = await library.Assets.LoadAsync(
            AssetHandle<Note>.None,
            null,
            TestContext.Current.CancellationToken
        );

        Assert.False(loaded.Ok);
    }

    [Fact]
    public void FindGivesTheHandleOfTheAssetAtAPath()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");

        AssetHandle<Note> found = library.Assets.Find<Note>("Tests/First.note");

        Assert.Equal(note, found);
    }

    [Fact]
    public async Task AChangedFileMakesItsHeldAssetAgain()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        Result<Note> held = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);
        library.Write<Note>("First.note", 1, "after");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.Equal("after", loaded.Value?.Text);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task AChangedFilePublishesTheChangeOfItsAsset()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        Result<Note> held = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);
        _ = TakeChanged(library.Events);

        library.Write<Note>("First.note", 1, "after");

        Assert.Contains(TakeChanged(library.Events), changed => changed.Id == note.Id);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task AFailedReloadKeepsTheAssetThatLoadedBefore()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        Result<Note> held = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);
        library.Notes.Fails = true;
        library.Write<Note>("First.note", 1, "after");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.Same(held.Value, loaded.Value);
    }

    [Fact]
    public async Task AnAssetMadeFromAChangedAssetIsMadeAgain()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        PageFile pages = new(library.Assets, library.Handles, note, isMadeFromNote: true);
        using Subscription registered = library.Assets.RegisterImporter(pages);
        AssetHandle<Page> page = library.Write<Page>("First.page", 2, "paper");
        Result<Page> held = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);
        library.Write<Note>("First.note", 1, "after");

        Result<Page> loaded = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);

        Assert.Equal("after", loaded.Value?.Text);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task AnAssetThatRefersToAChangedAssetIsNotMadeAgain()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        PageFile pages = new(library.Assets, library.Handles, note, isMadeFromNote: false);
        using Subscription registered = library.Assets.RegisterImporter(pages);
        AssetHandle<Page> page = library.Write<Page>("First.page", 2, "paper");
        Result<Page> held = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);
        library.Write<Note>("First.note", 1, "after");

        Result<Page> loaded = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);

        Assert.Same(held.Value, loaded.Value);
    }

    [Fact]
    public async Task GetDependenciesGivesTheAssetsThatAnAssetRefersTo()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        PageFile pages = new(library.Assets, library.Handles, note, isMadeFromNote: false);
        using Subscription registered = library.Assets.RegisterImporter(pages);
        AssetHandle<Page> page = library.Write<Page>("First.page", 2, "paper");
        Result<Page> held = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);

        IReadOnlySet<ulong> dependencies = library.Assets.GetDependencies(page.Id);

        Assert.Contains(note.Id, dependencies);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task AnAssetThatLoadsItselfAsItIsMadeFails()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        SelfPageFile pages = new(library.Assets);
        using Subscription registered = library.Assets.RegisterImporter(pages);
        AssetHandle<Page> page = library.Write<Page>("First.page", 2, "paper");

        Result<Page> loaded = await library.Assets.LoadAsync(page, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
        GC.KeepAlive(note);
    }

    [Fact]
    public async Task AnAssetThatNothingHoldsIsImportedAgainAtTheNextLoad()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        WeakReference held = await LoadAndLetGoAsync(library.Assets, note);
        await CollectAsync(held);

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.Equal(2, library.Notes.Count);
        GC.KeepAlive(loaded);
    }

    [Fact]
    public async Task AChangedFileDoesNotImportAnAssetThatNothingHolds()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        WeakReference held = await LoadAndLetGoAsync(library.Assets, note);
        await CollectAsync(held);

        library.Write<Note>("First.note", 1, "after");

        Assert.Equal(1, library.Notes.Count);
    }

    [Fact]
    public async Task AChangedFileStartsNoLoadOfAnAssetThatNothingHolds()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "before");
        WeakReference held = await LoadAndLetGoAsync(library.Assets, note);
        await CollectAsync(held);

        library.Write<Note>("First.note", 1, "after");

        Assert.False(library.Assets.HasLoadsInFlight);
    }

    [Fact]
    public async Task ADeletedFileFailsTheLoadOfItsAsset()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        Result<Note> held = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);
        library.Delete("First.note");

        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task ALoadOfAnIdThatNoFileHasFails()
    {
        using Library library = new();
        AssetHandle<Note> missing = new(7);

        Result<Note> loaded = await library.Assets.LoadAsync(missing, null, TestContext.Current.CancellationToken);

        Assert.False(loaded.Ok);
    }

    [Fact]
    public async Task AnIdNoFileHadIsReloadedOnceAFileWithItIsAdded()
    {
        using Library library = new();
        AssetHandle<Note> missing = new(7);
        _ = await library.Assets.LoadAsync(missing, null, TestContext.Current.CancellationToken);
        _ = TakeChanged(library.Events);

        library.Write<Note>("Added.note", missing.Id, "added");

        Assert.Contains(TakeChanged(library.Events), changed => changed.Id == missing.Id);
    }

    [Fact]
    public async Task HasLoadsInFlightIsTrueWhileAnImportRuns()
    {
        using Library library = new();
        library.Notes.Held = new TaskCompletionSource();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        Task<Result<Note>> load = library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        bool isLoading = library.Assets.HasLoadsInFlight;

        library.Notes.Held.SetResult();
        Result<Note> loaded = await load.ConfigureAwait(true);
        Assert.True(isLoading);
        GC.KeepAlive(loaded);
    }

    [Fact]
    public async Task HasLoadsInFlightIsFalseOnceTheAssetLoaded()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        Result<Note> loaded = await library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        bool isLoading = library.Assets.HasLoadsInFlight;

        Assert.False(isLoading);
        GC.KeepAlive(loaded);
    }

    [Fact]
    public async Task ALoadInProgressIsCanceledWhenTheAssetsEnd()
    {
        Library library = new();
        library.Notes.Held = new TaskCompletionSource();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        Task<Result<Note>> load = library.Assets.LoadAsync(note, null, TestContext.Current.CancellationToken);

        library.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
        library.Notes.Held.SetResult();
    }

    [Fact]
    public async Task AGeneratedAssetIsWhatItsGeneratorMakesOfItsSource()
    {
        using Library library = new();
        using Subscription registered = library.Assets.RegisterGenerator(new Lengths());
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        AssetHandle<Length> length = library.Assets.GetGenerated<Note, Length>(note);

        Result<Length> loaded = await library.Assets.LoadAsync(length, null, TestContext.Current.CancellationToken);

        Assert.Equal(3, loaded.Value?.Count);
    }

    [Fact]
    public async Task AGeneratedAssetIsMadeAgainWhenItsSourceChanges()
    {
        using Library library = new();
        using Subscription registered = library.Assets.RegisterGenerator(new Lengths());
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");
        AssetHandle<Length> length = library.Assets.GetGenerated<Note, Length>(note);
        Result<Length> held = await library.Assets.LoadAsync(length, null, TestContext.Current.CancellationToken);
        library.Write<Note>("First.note", 1, "more ink");

        Result<Length> loaded = await library.Assets.LoadAsync(length, null, TestContext.Current.CancellationToken);

        Assert.Equal(8, loaded.Value?.Count);
        GC.KeepAlive(held);
    }

    [Fact]
    public async Task AGeneratedAssetIsTheSameInTheNextRun()
    {
        MemoryFileSystem files = new();
        Library first = new(files);
        using Subscription registered = first.Assets.RegisterGenerator(new Lengths());
        AssetHandle<Note> note = first.Write<Note>("First.note", 1, "ink");
        _ = await first.Assets.LoadAsync(
            first.Assets.GetGenerated<Note, Length>(note),
            null,
            TestContext.Current.CancellationToken
        );
        first.Dispose();
        using Library second = new(files);
        using Subscription registeredAgain = second.Assets.RegisterGenerator(new Lengths());

        Result<Length> loaded = await second.Assets.LoadAsync(
            second.Assets.GetGenerated<Note, Length>(note),
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(3, loaded.Value?.Count);
    }

    [Fact]
    public async Task AGeneratedAssetIsNotGeneratedAgainInTheNextRun()
    {
        MemoryFileSystem files = new();
        Library first = new(files);
        using Subscription registered = first.Assets.RegisterGenerator(new Lengths());
        AssetHandle<Note> note = first.Write<Note>("First.note", 1, "ink");
        _ = await first.Assets.LoadAsync(
            first.Assets.GetGenerated<Note, Length>(note),
            null,
            TestContext.Current.CancellationToken
        );
        first.Dispose();
        using Library second = new(files);
        Lengths lengths = new();
        using Subscription registeredAgain = second.Assets.RegisterGenerator(lengths);

        Result<Length> loaded = await second.Assets.LoadAsync(
            second.Assets.GetGenerated<Note, Length>(note),
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(0, lengths.Count);
        GC.KeepAlive(loaded);
    }

    [Fact]
    public void GetGeneratedGivesNoneWhenNoGeneratorMakesTheType()
    {
        using Library library = new();
        AssetHandle<Note> note = library.Write<Note>("First.note", 1, "ink");

        AssetHandle<Length> length = library.Assets.GetGenerated<Note, Length>(note);

        Assert.Equal(AssetHandle<Length>.None, length);
    }

    // Each AssetChanged that was published, taken as a frame takes it.
    private static AssetChanged[] TakeChanged(EventCoordinator events)
    {
        events.Take();

        return events.GetTaken<AssetChanged>().ToArray();
    }

    // Loads the asset and keeps nothing of it. It is a method of its own, so that the caller holds no reference to
    // the asset when it returns.
    [MethodImpl(MethodImplOptions.NoInlining)]
    // Loads a note and holds it only weakly, so that the caller can see when it is collected.
    private static async Task<WeakReference> LoadAndLetGoAsync(Assets assets, AssetHandle<Note> note)
    {
        Result<Note> loaded = await assets
            .LoadAsync(note, null, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        return new WeakReference(loaded.Value);
    }

    // Collects until the object is gone. It continues on a new stack each time: the stack that completed a load can
    // still hold what the load made, and one collection does not always free it.
    private static async Task CollectAsync(WeakReference held)
    {
        for (int attempt = 0; attempt < 100 && held.IsAlive; attempt++)
        {
            await Task.Yield();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        if (held.IsAlive)
            throw new InvalidOperationException("The asset was not collected.");
    }

    // The assets over one folder of a file system in memory, with the note, page and length types and the importer
    // of the notes.
    private sealed class Library : Disposable
    {
        private const string Folder = "Project";

        private readonly MemoryFileSystem _files;

        private readonly App _app;

        public Library()
            : this(new MemoryFileSystem()) { }

        public Library(MemoryFileSystem files)
        {
            _files = files;
            // The asset cache keeps what a generator makes for one project.
            FakeTime time = new();
            Log log = new(time);
            Folders folders = TestFolders.Create();
            _app = new App(time, _ => { }, log)
            {
                Project = new Project
                {
                    Name = "Tests",
                    Gems = [],
                    Path = "Tests.magic",
                },
            };
            Track(_app);
            Track(Metrics);

            // A new project ends the run that was. The next run starts here, as the host starts it.
            _app.Start();
            files.CreateDirectory(Folder);
            Assets = new Assets(
                files,
                folders,
                new JsonDialect(Registration.Core.Given.Contexts, Handles),
                Handles,
                new AssetCache(files, folders, _app, time, log),
                Events,
                Metrics,
                _app,
                time,
                log
            );
            Track(Assets);
            Track(
                Assets.RegisterTypes(
                    "Tests",
                    [
                        static assets => assets.CreateType<Note>(),
                        static assets => assets.CreateType<Page>(),
                        static assets => assets.CreateType<Length>(),
                    ]
                )
            );
            Track(Assets.RegisterImporter(Notes));
            Assets.AddDirectory(Folder, "Tests");
        }

        public EventCoordinator Events { get; } = new();

        public Metrics Metrics { get; } = new();

        public HandleRecords Handles { get; } = new();

        public NoteFile Notes { get; } = new();

        public Assets Assets { get; }

        // Writes the file and its sidecar, and tells the assets that the file changed.
        public AssetHandle<T> Write<T>(string name, ulong id, string text)
            where T : IAsset<T>
        {
            string file = IFileSystem.Combine(Folder, name);
            _files.WriteText(file, text);
            _files.WriteText(file + ".meta", $$"""{ "id": {{id}}, "type": "{{typeof(T).Name}}" }""");
            Assets.Reload([file]);

            return new AssetHandle<T>(id);
        }

        // Deletes the file and its sidecar, and tells the assets that the file changed.
        public void Delete(string name)
        {
            string file = IFileSystem.Combine(Folder, name);
            _files.Delete(file);
            _files.Delete(file + ".meta");
            Assets.Reload([file]);
        }
    }

    // Text in a file.
    private sealed class Note(string text) : IAsset<Note>
    {
        public string Text => text;
    }

    // Text that an import takes from a note.
    private sealed class Page(string text) : IAsset<Page>
    {
        public string Text => text;
    }

    // How many characters a note has, which a generator makes.
    private sealed class Length(int count) : IAsset<Length>
    {
        public int Count => count;
    }

    // Reads a note, and counts the imports. A test can make it fail, throw, or wait.
    private sealed class NoteFile : IAssetImporter<Note>
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public bool Fails { get; set; }

        public bool Throws { get; set; }

        // When set, each import waits until it completes.
        public TaskCompletionSource? Held { get; set; }

        public int Version => 1;

        public ImmutableArray<string> Extensions => [".note"];

        public async Task<Result<Note>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        )
        {
            Interlocked.Increment(ref _count);
            if (Held is { } held)
                await held.Task.ConfigureAwait(false);

            if (Throws)
                throw new FormatException("The note cannot be read.");

            return Fails
                ? Result.Failure("the note is torn.")
                : Result.Success(new Note(Encoding.UTF8.GetString(file.Bytes.Span)));
        }
    }

    // Makes a page with the text of a note. It loads the note as what the page is made from, or only records that
    // the page refers to it.
    private sealed class PageFile(Assets assets, HandleRecords handles, AssetHandle<Note> note, bool isMadeFromNote)
        : IAssetImporter<Page>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions => [".page"];

        public async Task<Result<Page>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        )
        {
            if (!isMadeFromNote)
            {
                handles.Add(note.Id);

                return Result.Success(new Page(string.Empty));
            }

            Result<Note> from = await assets.LoadAsync(note, file.Id, progress, cancel).ConfigureAwait(false);

            return from.Ok ? Result.Success(new Page(from.Value.Text)) : Result.Failure(from.Error);
        }
    }

    // Makes a page that loads itself as it is made.
    private sealed class SelfPageFile(Assets assets) : IAssetImporter<Page>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions => [".page"];

        public async Task<Result<Page>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        )
        {
            Result<Page> self = await assets
                .LoadAsync(new AssetHandle<Page>(file.Id), file.Id, progress, cancel)
                .ConfigureAwait(false);

            return self.Ok ? Result.Success(new Page(self.Value.Text)) : Result.Failure(self.Error);
        }
    }

    // Generates the length of a note, and counts what it generates.
    private sealed class Lengths : IAssetGenerator<Note, Length>
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public string Tag => string.Empty;

        public int Version => 1;

        public Result<Length> Generate(Note source, string sourceName, string name)
        {
            Interlocked.Increment(ref _count);

            return Result.Success(new Length(source.Text.Length));
        }

        public void Write(Length value, IBufferWriter<byte> bytes) => bytes.Write(BitConverter.GetBytes(value.Count));

        public Result<Length> Read(ReadOnlySpan<byte> bytes) => Result.Success(new Length(BitConverter.ToInt32(bytes)));
    }
}
