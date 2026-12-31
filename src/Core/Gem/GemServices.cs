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

// The services of a run: the parts and settings of Core and of each gem join them, each to be made when it is first
// asked for. So a part that another part takes is made before it.
//
// A gem that provides what Core or another gem provides already is logged and left out. A part that cannot be made
// fails its gem, and the others go on without it. The run ends in the reverse order of its start when this is
// disposed, the log sinks last.
internal sealed class GemServices : Disposable
{
    private readonly Services _services;

    private readonly Settings _settings;

    private readonly App _app;

    private readonly Log _log;

    // Each part that Core took, so that a part that is provided as two types is taken one time.
    private readonly HashSet<object> _taken = [with(ReferenceEqualityComparer.Instance)];

    private readonly List<(ILogSink Sink, Subscription Registered)> _logSinks = [];

    internal GemServices(
        IReadOnlyList<RegisteredGem> registeredGems,
        Services services,
        Settings settings,
        App app,
        Log log
    )
    {
        _services = services;
        _settings = settings;
        _app = app;
        _log = log;

        // Tracked before each part, so it runs after them as the run ends.
        Track(EndLogSinks);

        // Core's come first, so they end last.
        Core = Provide(Registration.Core);
        Cli = Provide(Registration.CLI);
        Rendering = Provide(Registration.Rendering);

        List<StartedGem> gems = [];
        foreach (RegisteredGem registered in registeredGems)
        {
            if (FindClash(registered) is { } clash)
                _log.Error(clash);
            else
                gems.Add(Provide(registered));
        }

        Gems = gems;

        // A part that no gem provides gets the stand-in of Core, which is made when a part first takes it.
        StartedGem standIns = new(Registration.StandIns);
        foreach (ProvidedPart part in standIns.Given.Parts.Where(part => services.FindOwner(part.Type) is null))
        {
            Track(services.Add(part.Type, standIns.Name, parts => CreatePart(standIns, part, parts)));
        }

        // The JSON format of the run reads the types of each gem and never changes, so what it is made from joins the
        // services here: after the last gem, and before the first part that reads a file.
        Track(
            services.Add(
                new JsonContexts([.. Core.Given.Contexts, .. gems.SelectMany(static gem => gem.Given.Contexts)])
            )
        );
    }

    internal StartedGem Core { get; }

    internal StartedGem Cli { get; }

    internal StartedGem Rendering { get; }

    // The gems of the project that have no clash, in the order that the project lists them.
    internal IReadOnlyList<StartedGem> Gems { get; }

    // Whether a part took the GPU that a gem provides.
    internal bool HasGpu => _taken.Any(static part => part is IGraphicsApi);

    // Ends what a gem registered with the run, in the one order that the parts end in.
    internal void EndWithRun(Subscription registered) => Track(registered);

    // A missing part, a gem it needs that was not started, or a part that can't start says why in the message;
    // anything else is a bug in the gem, and its stack says where.
    internal void Fail(StartedGem gem, Exception ex)
    {
        if (gem.HasFailed)
            return;

        string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
        _log.Error($"Gem {gem.Name} was not started: {why}");
        gem.HasFailed = true;
        gem.Components.Dispose();
    }

    // Why the gem is refused when Core or another gem already provides one of its types, or null.
    private string? FindClash(RegisteredGem gem)
    {
        IEnumerable<Type> types = gem
            .Given.Parts.Select(part => part.Type)
            .Concat(gem.Given.StoredSettings.Select(stored => stored.Type));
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

    // Adds what the gem makes to the services: each part, and its settings with their defaults and overrides.
    private StartedGem Provide(RegisteredGem registered)
    {
        StartedGem gem = new(registered);
        foreach (ProvidedPart part in gem.Given.Parts)
        {
            Track(_services.Add(part.Type, gem.Name, parts => CreatePart(gem, part, parts)));
        }

        foreach (StoredSettings stored in gem.Given.StoredSettings)
        {
            Track(_services.Add(stored.Type, gem.Name, parts => CreateSettings(stored, parts)));
        }

        return gem;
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
    private object CreatePart(StartedGem gem, ProvidedPart part, Services parts)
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
    private void Take(StartedGem gem, object part)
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
