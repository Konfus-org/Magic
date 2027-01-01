using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Setting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

// The gems of one run. A gem joins the run with Register: its parts and settings join the services, each to be made
// when it is first asked for. So a part that another part takes is made before it.
//
// A gem that provides what a gem before it provides is logged and refused, so Core's own gems register first. A part
// that cannot be made fails its gem, and the others go on without it. Disposing it takes back each registration and
// ends each part, in the reverse order of the run, the log sinks last.
internal sealed class GemRegistry : Disposable
{
    private readonly Services _services;

    private readonly Settings _settings;

    private readonly App _app;

    private readonly Log _log;

    private readonly List<LoadedGem> _gems = [];

    // Each part that Core took, so that a part that is provided as two types is taken one time.
    private readonly HashSet<object> _taken = [with(ReferenceEqualityComparer.Instance)];

    private readonly List<(ILogSink Sink, Subscription Registered)> _logSinks = [];

    internal GemRegistry(Services services, Settings settings, App app, Log log)
    {
        _services = services;
        _settings = settings;
        _app = app;
        _log = log;

        // Tracked before each part, so it runs after them as the run ends.
        Track(EndLogSinks);
    }

    // Each gem of the run, in the order that they registered.
    internal IReadOnlyList<LoadedGem> Gems => _gems;

    // Whether a part took the GPU that a gem provides.
    internal bool HasGpu => _taken.Any(static part => part is IGraphicsApi);

    // Adds the gem to the run: what it makes joins the services, each part and its settings with their defaults and
    // overrides. It returns false for a gem that provides what a gem of the run provides already.
    internal bool Register(LoadedGem gem)
    {
        if (FindClash(gem) is { } clash)
        {
            _log.Error(clash);

            return false;
        }

        foreach (ProvidedPart part in gem.Registration.Parts)
        {
            Track(_services.Add(part.Type, gem.Name, parts => CreatePart(gem, part, parts)));
        }

        foreach (StoredSettings stored in gem.Registration.StoredSettings)
        {
            Track(_services.Add(stored.Type, gem.Name, parts => CreateSettings(stored, parts)));
        }

        _gems.Add(gem);

        return true;
    }

    // Adds only the parts of the gem that no gem of the run provides: what Core gives in place of them, so that no
    // reader checks for null. Call it after the last gem.
    internal void RegisterStandIns(LoadedGem standIns)
    {
        foreach (ProvidedPart part in standIns.Registration.Parts.Where(part => _services.FindOwner(part.Type) is null))
        {
            Track(_services.Add(part.Type, standIns.Name, parts => CreatePart(standIns, part, parts)));
        }
    }

    // Ends what a gem registered with the run, in the one order that the parts end in.
    internal void EndWithRun(Subscription registered) => Track(registered);

    // A missing part, a gem it needs that was not started, or a part that can't start says why in the message;
    // anything else is a bug in the gem, and its stack says where.
    internal void Fail(LoadedGem gem, Exception ex)
    {
        if (gem.HasFailed)
            return;

        string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
        _log.Error($"Gem {gem.Name} was not started: {why}");
        gem.HasFailed = true;
        gem.Components.Dispose();
    }

    // Why the gem is refused when Core or another gem already provides one of its types, or null.
    private string? FindClash(LoadedGem gem)
    {
        IEnumerable<Type> types = gem
            .Registration.Parts.Select(part => part.Type)
            .Concat(gem.Registration.StoredSettings.Select(stored => stored.Type));
        HashSet<Type> own = [];
        foreach (Type type in types)
        {
            string? owner = own.Add(type) ? _services.FindOwner(type) : gem.Name;
            if (owner is null)
                continue;

            string who = owner == "Core" ? "Core" : $"gem {owner}";

            return $"Gem {gem.Name} provides {Services.FormatName(type)}, which {who} already provides.";
        }

        return null;
    }

    private object CreateSettings(StoredSettings stored, Services parts)
    {
        (object made, Subscription registered) = stored.Register(_settings, parts.Get<JsonFormat>());
        Track(registered);

        return made;
    }

    // Makes a part when it is first asked for, and gives Core what the part is. A part that cannot be made fails
    // its gem, and the part that asked for it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws is logged, and its gem does not start; the others go on."
    )]
    private object CreatePart(LoadedGem gem, ProvidedPart part, Services parts)
    {
        string notStarted = $"it needs {gem.Name}, which was not started.";
        if (gem.HasFailed)
            throw new InvalidOperationException(notStarted);

        object made;
        try
        {
            made = part.Create(parts);
        }
        catch (Exception ex)
        {
            Fail(gem, ex);

            throw new InvalidOperationException(notStarted);
        }

        Take(gem, made);

        return made;
    }

    // What Core does with a part, by what the part is. It ends in reverse order when the run ends: what Core took
    // of the part, then the part.
    private void Take(LoadedGem gem, object part)
    {
        if (!_taken.Add(part))
            return;

        if (part is ILogSink sink)
            _logSinks.Add((sink, _log.Register(sink)));
        else
            Track(() => (part as IDisposable)?.Dispose());

        // A headless run has no window. The window is the gem's, which can't unload while the app holds it.
        if (part is IWindow window && !_app.IsHeadless)
        {
            _app.Window = window;
            Track(() => _app.Window = null);
        }

        // The assets are a part of Core themselves, so they are asked for here, when a part needs them.
        if (part is IAssetImporter importer)
            Track(importer.RegisterWith(_services.Get<Assets>()));

        if (part is IAssetGenerator generator)
            Track(generator.RegisterWith(_services.Get<Assets>()));

        if (part is IHookIntoWorldSave saveHooks)
            gem.SaveHooks.Add(saveHooks);

        if (part is IHookIntoDomainLoading loadingHooks)
            gem.LoadingHooks.Add(loadingHooks);
    }

    // A log sink ends after each other part, so that it gets each line of its run. In the same step, the log starts
    // to keep the lines for the sinks of the next run.
    private void EndLogSinks()
    {
        _log.KeepLines(_logSinks.Select(static sink => sink.Registered));
        for (int i = _logSinks.Count - 1; i >= 0; i--)
        {
            (_logSinks[i].Sink as IDisposable)?.Dispose();
        }
    }
}
