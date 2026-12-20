using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// Writes error reports: a zip with the screenshots, the log of this run, the state of the run and a note.
/// </summary>
/// <remarks>
/// A report is <c>Error_&lt;domain&gt;_&lt;x&gt;_&lt;y&gt;_&lt;z&gt;_&lt;time&gt;.zip</c> in the setting's folder, or
/// in <c>Magic/Bug Reports</c> in the user's local application data. Its <c>report.json</c> holds the project, the
/// domains, the player's transform, the gems, the directional lights, each setting of each part that runs
/// (<c>Day.Hour</c> and <c>Window.Title</c> among them) and the OS. The log in the zip names the GPU, its driver and
/// the API.
/// </remarks>
public sealed class ErrorReportWriter
{
    /// <summary>
    /// How long a capture waits for the renderer to write its screenshots.
    /// </summary>
    private static readonly TimeSpan _screenshotTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How <c>report.json</c> is written: indented, for a person to read.
    /// </summary>
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    private readonly ErrorReportSettings _settings;

    private readonly App _app;

    private readonly World _world;

    private readonly Assets _assets;

    private readonly Settings _allSettings;

    private readonly IFileSystem _files;

    private readonly EventCoordinator _events;

    private readonly DebugViews _debugViews;

    private readonly IPlatform? _platform;

    /// <summary>
    /// How many times the gem updated: a capture reads it to wait for frames of the game.
    /// </summary>
    private int _updateCount;

    internal ErrorReportWriter(
        ErrorReportSettings settings,
        App app,
        World world,
        Assets assets,
        Settings allSettings,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        IPlatform? platform
    )
    {
        _settings = settings;
        _app = app;
        _world = world;
        _assets = assets;
        _allSettings = allSettings;
        _files = files;
        _events = events;
        _debugViews = debugViews;
        _platform = platform;
    }

    /// <summary>
    /// Takes the state of the run, makes the report's work folder and asks for the screenshots into it, one after the
    /// other, then waits until the renderer writes each. Start it on the game thread, which the state is read on, before
    /// anything more shows.
    /// </summary>
    /// <remarks>
    /// The first screenshot is the next frame as it shows. With <see cref="ErrorReportSettings.IncludesDebugViews"/>,
    /// the window then shows each other view for its screenshot, and the view that showed before comes back at the
    /// end. A screenshot that is not written in time is left out, with a warning. A capture that fails or is cancelled
    /// deletes the work folder. Give what it took to <see cref="WriteAsync"/>, which deletes the work folder after it.
    /// </remarks>
    public async Task<Result<ReportContents>> CaptureAsync(CancellationToken cancel)
    {
        string folder =
            _settings.Folder.Length > 0
                ? _settings.Folder
                : IFileSystem.Combine(UserFolders.GetProjectAgnosticFolder(), "Bug Reports");
        (Vector3 Position, Quaternion Rotation)? player = FindPlayer();
        Vector3 position = player?.Position ?? Vector3.Zero;
        string[] domains =
        [
            .. _world.Domains.Select(domain =>
                _assets.GetPath(domain) is { } path
                    ? Path.GetFileNameWithoutExtension(path)
                    : domain.Id.ToString(CultureInfo.InvariantCulture)
            ),
        ];
        string time = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string where = domains.Length > 0 ? string.Join('+', domains) : "NoDomain";
        string name = MakeFileName(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Error_{where}_{position.X:F1}_{position.Y:F1}_{position.Z:F1}_{time}"
            )
        );

        JsonObject details = new()
        {
            ["time"] = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
            ["project"] = _app.Project?.Name,
            ["domains"] = ToJson(domains),
            ["player"] = player is var (at, facing)
                ? new JsonObject
                {
                    ["position"] = new JsonArray(at.X, at.Y, at.Z),
                    ["rotation"] = new JsonArray(facing.X, facing.Y, facing.Z, facing.W),
                }
                : null,
            ["gems"] = ToJson(_app.Project?.Gems ?? []),
            ["lights"] = ReadDirectionalLights(),
            ["settings"] = ReadSettings(),
            ["system"] = new JsonObject
            {
                ["os"] = RuntimeInformation.OSDescription,
                ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
                ["runtime"] = RuntimeInformation.FrameworkDescription,
                ["processors"] = Environment.ProcessorCount,
            },
        };

        // The report's own folder, which holds its screenshots until the zip holds them.
        ReportContents contents = new(name, folder, [], details);
        string work = contents.WorkFolder;
        Result created = _files.CreateDirectory(work);
        if (!created.Ok)
            return Result.Failure($"the folder {work} could not be made: {created.Error}");

        // The frame as it shows comes first, then each other view, the finished picture among them.
        Guid? shown = _debugViews.Shown;
        details["shownView"] = shown?.ToString();
        List<(Guid? View, Screenshot Screenshot)> asked =
        [
            (shown, new Screenshot(IFileSystem.Combine(work, "screenshot.png"), "screenshot.png")),
        ];
        if (_settings.IncludesHdrScreenshot)
            asked.Add((shown, new Screenshot(IFileSystem.Combine(work, "screenshot.pfm"), "screenshot.pfm")));

        if (_settings.IncludesDebugViews)
        {
            foreach (Guid? view in _debugViews.All.Select(view => (Guid?)view.Id).Prepend(null))
            {
                if (view != shown)
                {
                    string fileName = view?.ToString() ?? "final";
                    asked.Add(
                        (view, new Screenshot(IFileSystem.Combine(work, $"{fileName}.png"), $"views/{fileName}.png"))
                    );
                }
            }
        }

        // The renderer saves one screenshot a frame, so each one is asked for when the one before is written.
        List<Screenshot> written = [];
        bool isCaptured = false;
        try
        {
            foreach ((Guid? view, Screenshot screenshot) in asked)
            {
                bool isShown = await ShowAsync(view, cancel).ConfigureAwait(false);
                if (isShown)
                    _events.Publish(new ScreenshotRequested(screenshot.Path));

                if (isShown && await WaitForFileAsync(screenshot.Path, cancel).ConfigureAwait(false))
                {
                    written.Add(screenshot);

                    continue;
                }

                Log.Warn(
                    $"The error report {name} has no {screenshot.Entry}: it was not shown and written in "
                        + $"{_screenshotTimeout.TotalSeconds} s."
                );
            }

            isCaptured = true;
        }
        finally
        {
            // The view that showed comes back, or the finished picture when its gem is gone.
            _debugViews.Shown = _debugViews.All.Any(view => view.Id == shown) ? shown : null;

            // A capture that failed or was cancelled leaves nothing behind.
            if (!isCaptured)
                DeleteWorkFolder(contents);
        }

        return Result.Success(contents with { Screenshots = written });
    }

    /// <summary>
    /// Writes the report of <paramref name="contents"/> with <paramref name="note"/> as its zip beside its work folder,
    /// deletes the work folder, and shows the zip in the file manager when
    /// <see cref="ErrorReportSettings.OpensFolder"/> says so and a platform gem is there.
    /// </summary>
    /// <remarks>
    /// The work folder goes also when the write fails or is cancelled, and the zip is whole or not there.
    /// </remarks>
    public async Task WriteAsync(ReportContents contents, string note, CancellationToken cancel)
    {
        string path = IFileSystem.Combine(contents.Folder, $"{contents.Name}.zip");
        Result written;
        try
        {
            Result<byte[]> zip = await MakeZipAsync(contents, note, cancel).ConfigureAwait(false);
            written = zip.Ok
                ? await _files.WriteAsync(path, zip.Value, cancel).ConfigureAwait(false)
                : Result.Failure(zip.Error);
        }
        finally
        {
            DeleteWorkFolder(contents);
        }

        if (!written.Ok)
        {
            Log.Error($"The error report {contents.Name} was not written: {written.Error}", onScreen: true);

            return;
        }

        Log.Info($"Wrote the error report {path}.", onScreen: true);
        if (_settings.OpensFolder)
            _platform?.RevealFile(path);
    }

    /// <summary>
    /// Counts a frame of the game, for a capture that waits for one. Game thread.
    /// </summary>
    internal void Update() => Interlocked.Increment(ref _updateCount);

    private static async Task AddAsync(ZipArchive archive, string name, byte[] contents, CancellationToken cancel)
    {
        // A PNG is compressed already.
        CompressionLevel level = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? CompressionLevel.NoCompression
            : CompressionLevel.Fastest;
        ZipArchiveEntry entry = archive.CreateEntry(name, level);
        Stream stream = await entry.OpenAsync(cancel).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
            await stream.WriteAsync(contents, cancel).ConfigureAwait(false);
    }

    private static JsonArray ToJson(IEnumerable<string> lines) => [.. lines.Select(line => JsonValue.Create(line))];

    /// <summary>
    /// <paramref name="name"/> with <c>_</c> for each character that a file name can not hold on some OS.
    /// </summary>
    private static string MakeFileName(string name) =>
        string.Create(
            name.Length,
            name,
            static (span, from) =>
            {
                for (int i = 0; i < from.Length; i++)
                {
                    char c = from[i];
                    span[i] = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_';
                }
            }
        );

    /// <summary>
    /// Deletes the work folder of <paramref name="contents"/> and its screenshots.
    /// </summary>
    private void DeleteWorkFolder(ReportContents contents)
    {
        Result deleted = _files.Delete(contents.WorkFolder, recursive: true);
        if (!deleted.Ok)
            Log.Warn($"The folder {contents.WorkFolder} of the error report {contents.Name} stays: {deleted.Error}");
    }

    /// <summary>
    /// The zip of the report: <c>report.json</c>, <c>note.txt</c>, the screenshots and the log of this run.
    /// </summary>
    private async Task<Result<byte[]>> MakeZipAsync(ReportContents contents, string note, CancellationToken cancel)
    {
        byte[]? log = null;
        if (Log.FilePath is { } logPath)
        {
            Result<byte[]> read = await _files.ReadBytesAsync(logPath, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Result.Failure($"the log {logPath} could not be read: {read.Error}");

            log = read.Value;
        }

        using MemoryStream bytes = new();
        using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            byte[] details = Encoding.UTF8.GetBytes(contents.Details.ToJsonString(_indented));
            await AddAsync(archive, "report.json", details, cancel).ConfigureAwait(false);
            await AddAsync(archive, "note.txt", Encoding.UTF8.GetBytes(note), cancel).ConfigureAwait(false);
            if (log is not null && Log.FilePath is { } written)
                await AddAsync(archive, Path.GetFileName(written), log, cancel).ConfigureAwait(false);

            foreach (Screenshot screenshot in contents.Screenshots)
            {
                Result<byte[]> shot = await _files.ReadBytesAsync(screenshot.Path, cancel).ConfigureAwait(false);
                if (!shot.Ok)
                    return Result.Failure($"the screenshot {screenshot.Path} could not be read: {shot.Error}");

                await AddAsync(archive, screenshot.Entry, shot.Value, cancel).ConfigureAwait(false);
            }
        }

        return Result.Success(bytes.ToArray());
    }

    /// <summary>
    /// Shows <paramref name="view"/> and waits until a frame that shows it can be drawn. False when the view went away,
    /// or the game did not update two times within <see cref="_screenshotTimeout"/>.
    /// </summary>
    /// <remarks>
    /// A frame that the render thread draws at this time can still show the view before, and it can draw the same frame
    /// of the game again. So the screenshot waits two frames of the game: the frame that takes its event then starts
    /// only when a frame that began after the change is drawn.
    /// </remarks>
    private async Task<bool> ShowAsync(Guid? view, CancellationToken cancel)
    {
        if (_debugViews.Shown == view)
            return true;

        _debugViews.Shown = view;
        int updateCount = Volatile.Read(ref _updateCount);
        long started = Stopwatch.GetTimestamp();
        while (Volatile.Read(ref _updateCount) - updateCount < 2)
        {
            if (Stopwatch.GetElapsedTime(started) > _screenshotTimeout)
                return false;

            await Task.Delay(1, cancel).ConfigureAwait(false);
        }

        return _debugViews.Shown == view;
    }

    /// <summary>
    /// Whether <paramref name="path"/> is there within <see cref="_screenshotTimeout"/>. The renderer writes it whole
    /// and then moves it in place, so a file that is there is complete.
    /// </summary>
    private async Task<bool> WaitForFileAsync(string path, CancellationToken cancel)
    {
        long started = Stopwatch.GetTimestamp();
        while (!_files.FileExists(path))
        {
            if (Stopwatch.GetElapsedTime(started) > _screenshotTimeout)
                return false;

            await Task.Delay(50, cancel).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// The transform of the first entity tagged player; null when none has one.
    /// </summary>
    private (Vector3 Position, Quaternion Rotation)? FindPlayer()
    {
        foreach (EcsChunk<Tags, Transform> chunk in _world.Query<Tags, Transform>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (chunk.First[i].Has(Tag.Player))
                    return (chunk.Second[i].Position, chunk.Second[i].Rotation);
            }
        }

        return null;
    }

    /// <summary>
    /// Each directional light, the sun and the moon: its mode, where its light goes, its height over the horizon in
    /// degrees and its intensity. The hour of a day cycle is the game's own, so the height is what says it here.
    /// </summary>
    private JsonArray ReadDirectionalLights()
    {
        JsonArray lights = [];
        foreach (EcsChunk<DirectionalLight, Transform> chunk in _world.Query<DirectionalLight, Transform>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                // A directional light shines along the +Z of its entity.
                Vector3 travel = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, chunk.Second[i].Rotation));
                float elevation = MathF.Asin(Math.Clamp(-travel.Y, -1, 1)) * (180 / MathF.PI);
                lights.Add(
                    new JsonObject
                    {
                        ["mode"] = chunk.First[i].Mode.ToString(),
                        ["direction"] = new JsonArray(travel.X, travel.Y, travel.Z),
                        ["elevationDegrees"] = elevation,
                        ["intensity"] = chunk.First[i].Intensity,
                    }
                );
            }
        }

        return lights;
    }

    private JsonObject ReadSettings()
    {
        JsonObject all = [];
        foreach (SettingProperty property in _allSettings.All)
            all[property.Key] = Json.WriteNode(property.Value, property.Type) is { Ok: true } json ? json.Value : null;

        return all;
    }
}
