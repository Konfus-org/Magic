using System.CommandLine;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.CommandLine;
using Magic.Ecs;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Scripting;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// A hook that Core calls each frame on the game thread, as <c>Update</c>.
/// </summary>
public delegate void FrameHook(in Frame frame);

/// <summary>
/// What a gem gives the engine, which the gem's <c>Registration.Register</c> fills: the parts that it makes, what
/// runs each frame, and the types that it declares.
/// </summary>
/// <remarks>
/// <para>
/// A gem has <c>public static class Registration</c> with <c>public static void Register(GemDescription gem)</c> in
/// its root namespace. The build finds it there, so a gem that has none does not build. Nothing makes a
/// <c>Registration</c>: it only describes, and each call returns the description, so the calls chain.
/// </para>
/// <para>
/// A part is one of the gem's own classes, and it holds the gem's state for one run. <see cref="Provides{T}"/> says
/// how to make it. Core makes each part one time, after the parts that it takes, and disposes them in reverse order
/// when the run ends. Core also takes a part by what it is: a log sink, an importer or exporter of assets, a hook
/// into the world's saves or the loading of a domain, an ECS, a platform, a window, a save serializer or a GPU.
/// </para>
/// <para>
/// A gem that takes a part of its own, directly or through other gems, is a cycle, and is not made.
/// </para>
/// </remarks>
public sealed class GemDescription
{
    internal GemDescription(string name) => Name = name;

    internal string Name { get; }

    internal HashSet<JsonSerializerContext> Contexts { get; } = [];

    internal List<ProvidedPart> Parts { get; } = [];

    internal List<StoredSettings> StoredSettings { get; } = [];

    internal List<Func<Services, Settings, Subscription>> PartSettings { get; } = [];

    internal List<Func<Assets, AssetType>> AssetTypes { get; } = [];

    /// <summary>
    /// Core's own importers and exporters, which need no service.
    /// </summary>
    internal List<object> AssetFiles { get; } = [];

    internal List<ComponentDefinition> Components { get; } = [];

    internal List<ScriptClass> Scripts { get; } = [];

    internal List<Func<Services, FrameHook>> Updates { get; } = [];

    internal List<Func<Services, FrameHook>> FixedUpdates { get; } = [];

    internal List<Func<Services, FrameHook>> LateUpdates { get; } = [];

    internal List<Func<Services, RenderStep>> Steps { get; } = [];

    internal List<Func<Services, Command>> Commands { get; } = [];

    internal List<Func<Services, DebugView>> DebugViews { get; } = [];

    /// <summary>
    /// Makes a part with <paramref name="make"/>, from what Core and the other gems provide, and provides it as
    /// <typeparamref name="T"/> to the gems and to the calls after it.
    /// </summary>
    /// <remarks>
    /// A part that others use through an interface is provided as the interface:
    /// <c>gem.Provides&lt;IWindow&gt;(static services =&gt; services.Get&lt;Window&gt;())</c>.
    /// </remarks>
    public GemDescription Provides<T>(Func<Services, T> make)
        where T : class
    {
        Parts.Add(new ProvidedPart(typeof(T), make));

        return this;
    }

    /// <summary>
    /// Runs the hook that <paramref name="hook"/> gives, such as <c>services.Get&lt;Window&gt;().Update</c>, one time
    /// a frame, to do the game's work.
    /// </summary>
    /// <remarks>
    /// The hooks of each kind run on the game thread, over the gems in the order that the project lists them, and in
    /// a gem in the order of its calls.
    /// </remarks>
    public GemDescription Update(Func<Services, FrameHook> hook)
    {
        Updates.Add(hook);

        return this;
    }

    /// <summary>
    /// Runs a hook that does not read the frame, as <see cref="Update(Func{Services, FrameHook})"/> does.
    /// </summary>
    public GemDescription Update(Func<Services, Action> hook) => Update(services => IgnoreFrame(hook(services)));

    /// <summary>
    /// Runs the hook that <paramref name="hook"/> gives for deterministic work that does not depend on the frame
    /// rate, such as physics.
    /// </summary>
    /// <remarks>
    /// It runs after the update hooks, as many times a frame as the clock owes, up to its limit. Each run gets one
    /// step's clocks and no messages.
    /// </remarks>
    public GemDescription FixedUpdate(Func<Services, FrameHook> hook)
    {
        FixedUpdates.Add(hook);

        return this;
    }

    /// <summary>
    /// Runs a hook that does not read the frame, as <see cref="FixedUpdate(Func{Services, FrameHook})"/> does.
    /// </summary>
    public GemDescription FixedUpdate(Func<Services, Action> hook) =>
        FixedUpdate(services => IgnoreFrame(hook(services)));

    /// <summary>
    /// Runs the hook that <paramref name="hook"/> gives for what follows from the frame's work: transforms,
    /// listeners, and what goes back to where it came from.
    /// </summary>
    public GemDescription LateUpdate(Func<Services, FrameHook> hook)
    {
        LateUpdates.Add(hook);

        return this;
    }

    /// <summary>
    /// Runs a hook that does not read the frame, as <see cref="LateUpdate(Func{Services, FrameHook})"/> does.
    /// </summary>
    public GemDescription LateUpdate(Func<Services, Action> hook) =>
        LateUpdate(services => IgnoreFrame(hook(services)));

    /// <summary>
    /// Runs the render step of a part on the render thread. It takes nothing from the other steps and makes nothing
    /// for them.
    /// </summary>
    public GemDescription Render(Func<Services, IRender> part)
    {
        Steps.Add(services => RenderStep.Of(part(services), Name));

        return this;
    }

    /// <summary>
    /// Runs the render step of a part that takes a <typeparamref name="TInput"/> on the render thread, after the steps
    /// that make what it takes.
    /// </summary>
    /// <param name="part">Gives the part, as <c>services.Get&lt;Renderer&gt;()</c>.</param>
    /// <param name="inputs">
    /// How the input is built from what the steps before it made, for an input that is a record of other steps'
    /// outputs. Left out, the input is one output of another step.
    /// </param>
    public GemDescription Render<TInput>(
        Func<Services, IRenderFrom<TInput>> part,
        Func<StepInputs, TInput>? inputs = null
    )
        where TInput : struct
    {
        Steps.Add(services => RenderStep.From(part(services), Name, inputs));

        return this;
    }

    /// <summary>
    /// Runs the render step of a part that makes a <typeparamref name="TOutput"/> for other steps on the render thread.
    /// </summary>
    public GemDescription Render<TOutput>(Func<Services, IRenderInto<TOutput>> part)
        where TOutput : struct
    {
        Steps.Add(services => RenderStep.Into(part(services), Name));

        return this;
    }

    /// <summary>
    /// Runs the render step of a part that takes a <typeparamref name="TInput"/> and makes a
    /// <typeparamref name="TOutput"/> on the render thread.
    /// </summary>
    /// <remarks>
    /// A part with more than one render step names the types of each: <c>gem.Render&lt;GBuffer, Picture&gt;(...)</c>.
    /// </remarks>
    public GemDescription Render<TInput, TOutput>(
        Func<Services, IRender<TInput, TOutput>> part,
        Func<StepInputs, TInput>? inputs = null
    )
        where TInput : struct
        where TOutput : struct
    {
        Steps.Add(services => RenderStep.Of(part(services), Name, inputs));

        return this;
    }

    /// <summary>
    /// Adds the console command that <paramref name="make"/> builds, or a <see cref="ConsoleQuery"/> under
    /// <c>query</c>, for the rest of the run.
    /// </summary>
    public GemDescription Command(Func<Services, Command> make)
    {
        Commands.Add(make);

        return this;
    }

    /// <summary>
    /// Adds the debug view that <paramref name="view"/> gives to the views that the user can show, for the rest of
    /// the run.
    /// </summary>
    public GemDescription DebugView(Func<Services, DebugView> view)
    {
        DebugViews.Add(view);

        return this;
    }

    /// <summary>
    /// Reads and writes the types of <paramref name="context"/>, the JSON context that .NET generates for the gem's
    /// assembly, for a gem whose files hold types that no other call names.
    /// </summary>
    /// <remarks>
    /// A call that takes a contract, such as <see cref="Settings{TSettings}(JsonTypeInfo{TSettings}, string)"/>, adds the
    /// context of that contract itself.
    /// </remarks>
    public GemDescription Json(JsonSerializerContext context)
    {
        Contexts.Add(context);

        return this;
    }

    /// <summary>
    /// Provides the gem's settings of type <typeparamref name="TSettings"/>, which the store makes with their defaults
    /// and the overrides, and which the console and <c>--configure</c> reach by their keys.
    /// </summary>
    /// <param name="contract">The type's property of the gem's JSON context, as <c>Contracts.Default.GemSettings</c>.</param>
    /// <param name="category">
    /// What comes before the name of each property in its key, as <c>Rendering.Shadows</c> in
    /// <c>Rendering.Shadows.MapSize</c>.
    /// </param>
    public GemDescription Settings<TSettings>(JsonTypeInfo<TSettings> contract, string category)
        where TSettings : class, new()
    {
        AddContext(contract);
        StoredSettings.Add(new StoredSettings(typeof(TSettings), store => store.Register(contract, category)));

        return this;
    }

    /// <summary>
    /// Makes the properties of <typeparamref name="TSettings"/> of a part that the gem makes itself, such as its
    /// window, reachable by keys under <paramref name="category"/>. Its values are not saved.
    /// </summary>
    /// <param name="part">Gives the part.</param>
    /// <param name="contract">The JSON contract of <typeparamref name="TSettings"/>, which lists its properties.</param>
    /// <param name="category">What comes before the name of each property in its key, as <c>Window</c>.</param>
    public GemDescription Settings<TSettings>(
        Func<Services, TSettings> part,
        JsonTypeInfo<TSettings> contract,
        string category
    )
        where TSettings : class
    {
        AddContext(contract);
        PartSettings.Add((services, store) => store.Register(part(services), contract, category));

        return this;
    }

    /// <summary>
    /// Declares the asset type <typeparamref name="TAsset"/>, which a <c>.meta</c> names by the name of the class. The
    /// gem gives an importer for it.
    /// </summary>
    public GemDescription Asset<TAsset>()
        where TAsset : class, IAsset<TAsset>
    {
        AssetTypes.Add(static assets => assets.CreateType<TAsset>());

        return this;
    }

    /// <summary>
    /// Declares the component struct <typeparamref name="T"/>, which files name by the name of the struct.
    /// </summary>
    /// <param name="contract">The type's property of the gem's JSON context, as <c>Contracts.Default.Spin</c>.</param>
    public GemDescription Component<T>(JsonTypeInfo<T> contract)
        where T : unmanaged, IComponent
    {
        AddContext(contract);
        Components.Add(ComponentDefinition.Create(contract));

        return this;
    }

    /// <summary>
    /// Declares the script class <typeparamref name="T"/>, which runs the script file of the same name, as
    /// <c>Spin.cs</c> runs <c>Spin</c>.
    /// </summary>
    /// <remarks>
    /// A published game cannot find a class by its name, so the code of a compiled language declares each class. The
    /// gem of the language makes the copies, and the gem that runs scripts runs them.
    /// </remarks>
    public GemDescription Script<T>()
        where T : class, IScript, new()
    {
        Scripts.Add(new ScriptClass(typeof(T).Name, static () => new T()));

        return this;
    }

    /// <summary>
    /// What <paramref name="register"/> gives for the gem named <paramref name="name"/>.
    /// </summary>
    internal static GemDescription Describe(string name, Action<GemDescription> register)
    {
        GemDescription gem = new(name);
        register(gem);

        return gem;
    }

    // Core's own asset type, with the part that reads and writes its files.
    internal GemDescription Asset<TAsset>(IAssetImporter<TAsset> file)
        where TAsset : class, IAsset<TAsset>
    {
        AssetFiles.Add(file);

        return Asset<TAsset>();
    }

    private static FrameHook IgnoreFrame(Action hook) => (in Frame _) => hook();

    // A generated contract knows the context that it is of.
    private void AddContext(JsonTypeInfo contract)
    {
        if (contract.OriginatingResolver is JsonSerializerContext context)
            Contexts.Add(context);
    }
}

/// <summary>
/// A part that a gem makes and provides as <paramref name="Type"/>.
/// </summary>
internal sealed record ProvidedPart(Type Type, Func<Services, object> Make);

/// <summary>
/// Settings that the store makes with their defaults and overrides when they are first asked for, provided as
/// <paramref name="Type"/>.
/// </summary>
internal sealed record StoredSettings(Type Type, Func<Settings, (object Settings, Subscription Registered)> Register);
