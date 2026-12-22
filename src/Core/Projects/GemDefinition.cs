using System.Collections.Immutable;
using System.CommandLine;
using System.Text.Json.Serialization;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Media;
using Magic.Scripting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Projects;

/// <summary>
/// What a gem's registration gave: how to make the gem, and how to reach each part that Core or another gem uses.
/// </summary>
/// <remarks>
/// <see cref="GemBuilder"/> and <see cref="EntryPointBuilder{T}"/> fill it. Each function takes the gem's made object, so
/// a part is reached only after its gem is made.
/// </remarks>
internal sealed class GemDefinition(string name)
{
    public string Name => name;

    public Func<Services, object>? Create { get; set; }

    public JsonSerializerContext? Json { get; set; }

    public List<ProvidedPart> Parts { get; } = [];

    public List<StoredSettings> Settings { get; } = [];

    public List<Func<object, Settings, Subscription>> SettingsParts { get; } = [];

    public List<Func<object, ILogSink>> LogSinks { get; } = [];

    public List<Func<object, IHookIntoWorldSave>> WorldSaveHooks { get; } = [];

    public List<Func<object, IHookIntoDomainLoading>> DomainLoadingHooks { get; } = [];

    public List<Action<Assets>> AssetTypes { get; } = [];

    public List<ComponentDefinition> Components { get; } = [];

    public List<AssetPart> Importers { get; } = [];

    public List<AssetPart> Exporters { get; } = [];

    public List<Func<object, RenderStep>> Steps { get; } = [];

    public List<Func<object, Command>> Commands { get; } = [];

    public List<ScriptClass> Scripts { get; } = [];

    public List<Func<object, IScriptFactory>> ScriptFactories { get; } = [];

    /// <summary>
    /// What Core takes from the made gem, such as its ECS or its platform, each with the call that gives it back.
    /// </summary>
    public List<Func<object, CoreParts, Subscription>> CoreParts { get; } = [];

    /// <summary>
    /// The gems that this gem needs, which load with it when the project does not list them.
    /// </summary>
    public ImmutableArray<string> Needs { get; init; } = [];

    public static GemDefinition Define(string name, GemEntryAttribute entry)
    {
        GemDefinition definition = new(name) { Needs = [.. entry.Needs] };
        entry.Register(new GemBuilder(definition));

        return definition;
    }
}

/// <summary>
/// What a gem's parts for Core go into: the app, which holds the platform and the window, the world, which holds the
/// ECS and the save serializer, and the GPU that Core renders with.
/// </summary>
internal sealed class CoreParts(App app, World world)
{
    public App App => app;

    public World World => world;

    /// <summary>
    /// The GPU of the gem that provides one, or null: with none, Core renders nothing.
    /// </summary>
    public IGraphicsApi? Gpu { get; set; }
}

/// <summary>
/// A part that a gem provides to the gems made after it, as <paramref name="Type"/>.
/// </summary>
internal sealed record ProvidedPart(Type Type, Func<object, object> Get);

/// <summary>
/// Settings that the store makes with their defaults and overrides, provided as <paramref name="Type"/>, and the call
/// that registers them with the store when their gem is made.
/// </summary>
internal sealed record StoredSettings(
    Type Type,
    Func<Settings, ISettings> Create,
    Func<Settings, ISettings, Subscription> Register
);

/// <summary>
/// A part that reads or writes the asset type <paramref name="Type"/>, and the call that registers it.
/// </summary>
internal sealed record AssetPart(Type Type, Func<object, Assets, Subscription> Register);
