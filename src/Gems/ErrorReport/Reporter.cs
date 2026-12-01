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
using Magic.Assets;
using Magic.Configuration;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// Writes error reports: a zip with the screenshots, the log of this run, the state of the run and a note.
/// </summary>
/// <remarks>
/// A report is <c>Error_&lt;domain&gt;_&lt;x&gt;_&lt;y&gt;_&lt;z&gt;_&lt;time&gt;.zip</c> in <see cref="Folder"/>. Its
/// <c>report.json</c> holds the project, the domains, the player's transform, the gems, the runtime state of each part
/// (<c>Day.Hour</c> among them), each setting, the OS and the GPU lines of the log.
/// </remarks>
public sealed class Reporter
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

    private readonly AssetManager _assets;

    private readonly Settings _allSettings;

    private readonly IRuntimeStateReader _states;

    private readonly IFileSystem _files;

    private readonly EventCoordinator _events;

    internal Reporter(
        ErrorReportSettings settings,
        App app,
        World world,
        AssetManager assets,
        Settings allSettings,
        IRuntimeStateReader states,
        IFileSystem files,
        EventCoordinator events
    )
    {
        _settings = settings;
        _app = app;
        _world = world;
        _assets = assets;
        _allSettings = allSettings;
        _states = states;
        _files = files;
        _events = events;
    }

    /// <summary>
    /// The folder that the reports go in: the setting's, or <c>Magic/Bug Reports</c> in the user's local application
    /// data.
    /// </summary>
    public string Folder =>
        _settings.Folder.Length > 0
            ? _settings.Folder
            : _files.Combine(UserFolders.GetAppFolder(_files), "Bug Reports");

    /// <summary>
    /// Takes the state of the run and asks for the screenshots of the next frame, then waits until the renderer writes
    /// them. Start it on the game thread, which the state is read on, before anything more shows.
    /// </summary>
    /// <remarks>
    /// A screenshot that is not written in time is left out, with a warning.
    /// </remarks>
    public async Task<Capture> CaptureAsync(CancellationToken cancel)
    {
        string folder = Folder;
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
            ["state"] = _states.ReadAll(),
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

        List<string> asked = [_files.Combine(folder, $"{name}.png")];
        if (_settings.IncludesHdrScreenshot)
            asked.Add(_files.Combine(folder, $"{name}.pfm"));

        foreach (string path in asked)
            _events.Publish(new ScreenshotRequested(path));

        List<string> written = [];
        foreach (string path in asked)
        {
            if (await WaitForFileAsync(path, cancel).ConfigureAwait(false))
            {
                written.Add(path);
            }
            else
            {
                Log.Warn(
                    $"The error report {name} has no {Path.GetExtension(path)} screenshot: none was written in "
                        + $"{_screenshotTimeout.TotalSeconds} s."
                );
            }
        }

        return new Capture(name, folder, written, details);
    }

    /// <summary>
    /// Writes the report of <paramref name="capture"/> with <paramref name="note"/> as its zip, deletes its
    /// screenshots, which the zip now holds, and opens its folder when the setting says so.
    /// </summary>
    public async Task<Result<string>> WriteAsync(Capture capture, string note, CancellationToken cancel)
    {
        string path = _files.Combine(capture.Folder, $"{capture.Name}.zip");
        Result<byte[]> zip = await MakeZipAsync(capture, note, cancel).ConfigureAwait(false);
        Result written = zip.Ok
            ? await _files.WriteAsync(path, zip.Value, cancel).ConfigureAwait(false)
            : Result.Failure(zip.Error);
        if (!written.Ok)
        {
            Log.Error($"The error report {capture.Name} was not written: {written.Error}", onScreen: true);

            return Result.Failure(written.Error);
        }

        Discard(capture);
        Log.Info($"Wrote the error report {path}.", onScreen: true);
        if (_settings.OpensFolder)
            FileManager.Show(path, capture.Folder);

        return Result.Success(path);
    }

    /// <summary>
    /// Deletes the screenshots of <paramref name="capture"/>, for a report that is written or not wanted.
    /// </summary>
    public void Discard(Capture capture)
    {
        foreach (string screenshot in capture.Screenshots)
        {
            Result deleted = _files.Delete(screenshot);
            if (!deleted.Ok)
                Log.Warn($"The screenshot {screenshot} of the error report {capture.Name} stays: {deleted.Error}");
        }
    }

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
    /// The zip of the report: <c>report.json</c>, <c>note.txt</c>, the screenshots and the log of this run.
    /// </summary>
    private async Task<Result<byte[]>> MakeZipAsync(Capture capture, string note, CancellationToken cancel)
    {
        byte[]? log = null;
        if (Log.FilePath is { } logPath)
        {
            Result<byte[]> read = await _files.ReadBytesAsync(logPath, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Result.Failure($"the log {logPath} could not be read: {read.Error}");

            log = read.Value;
        }

        // The log names the GPU, its driver and the API in its lines with "GPU: ".
        capture.Details["gpu"] = ToJson(
            (log is null ? string.Empty : Encoding.UTF8.GetString(log))
                .Split('\n')
                .Where(line => line.Contains("GPU: ", StringComparison.Ordinal))
                .Select(line => line.TrimEnd('\r'))
        );

        using MemoryStream bytes = new();
        using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            byte[] details = Encoding.UTF8.GetBytes(capture.Details.ToJsonString(_indented));
            await AddAsync(archive, "report.json", details, cancel).ConfigureAwait(false);
            await AddAsync(archive, "note.txt", Encoding.UTF8.GetBytes(note), cancel).ConfigureAwait(false);
            if (log is not null && Log.FilePath is { } written)
                await AddAsync(archive, Path.GetFileName(written), log, cancel).ConfigureAwait(false);

            foreach (string screenshot in capture.Screenshots)
            {
                Result<byte[]> shot = await _files.ReadBytesAsync(screenshot, cancel).ConfigureAwait(false);
                if (!shot.Ok)
                    return Result.Failure($"the screenshot {screenshot} could not be read: {shot.Error}");

                string entry = $"screenshot{Path.GetExtension(screenshot)}";
                await AddAsync(archive, entry, shot.Value, cancel).ConfigureAwait(false);
            }
        }

        return Result.Success(bytes.ToArray());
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
        foreach (Setting setting in _allSettings.Options)
        {
            Result<JsonElement> value = Json.Write(setting.Value, setting.Type);
            all[setting.Key] = value.Ok ? JsonNode.Parse(value.Value.GetRawText()) : null;
        }

        return all;
    }
}
