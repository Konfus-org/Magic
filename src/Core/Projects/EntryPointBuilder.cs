using System.CommandLine;
using System.Text.Json.Serialization.Metadata;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Scripting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Projects;

/// <summary>
/// Names the parts of a gem's object, which <see cref="GemBuilder.EntryPoint{T}"/> makes, and what Core does with each.
/// </summary>
/// <remarks>
/// Each call returns the builder, so the calls chain. A part that no call names is the gem's own, and nothing outside
/// the gem reaches it.
/// </remarks>
public sealed class EntryPointBuilder<T>
    where T : class
{
    private readonly GemDefinition _gem;

    internal EntryPointBuilder(GemDefinition gem) => _gem = gem;

    /// <summary>
    /// Makes the properties of <typeparamref name="TSettings"/> of a part that the gem makes itself, such as its
    /// window, reachable by <paramref name="keys"/>. Its values are not saved.
    /// </summary>
    /// <param name="get">Gives the part.</param>
    /// <param name="contract">The JSON contract of <typeparamref name="TSettings"/>, which lists its properties.</param>
    /// <param name="keys">The category of the keys, which the gem picks for the part.</param>
    public EntryPointBuilder<T> Settings<TSettings>(
        Func<T, TSettings> get,
        JsonTypeInfo<TSettings> contract,
        SettingsKeys keys
    )
        where TSettings : class, ISettings
    {
        _gem.SettingsParts.Add((made, store) => store.Register(get((T)made), contract, keys));

        return this;
    }

    /// <summary>
    /// Provides a part as <typeparamref name="TPart"/> to Core and to the gems made after it. One gem provides each type.
    /// </summary>
    public EntryPointBuilder<T> Provides<TPart>(Func<T, TPart> get)
        where TPart : class
    {
        _gem.Parts.Add(new ProvidedPart(typeof(TPart), made => get((T)made)));

        return this;
    }

    /// <summary>
    /// Provides the ECS that holds the world's entities, which the world runs on.
    /// </summary>
    public EntryPointBuilder<T> Ecs(Func<T, IEcs> get) =>
        TakenByCore(get, static (ecs, core) => core.World.Register(ecs));

    /// <summary>
    /// Provides the serializer that writes and reads the world's saves.
    /// </summary>
    public EntryPointBuilder<T> SaveSerializer(Func<T, ISaveSerializer> get) =>
        TakenByCore(get, static (serializer, core) => core.World.Register(serializer));

    /// <summary>
    /// Provides the platform: the clock, the events and the input of the operating system.
    /// </summary>
    public EntryPointBuilder<T> Platform(Func<T, IPlatform> get) =>
        TakenByCore(
            get,
            static (platform, core) =>
            {
                core.App.Platform = platform;

                return new Subscription(() => core.App.Platform = null);
            }
        );

    /// <summary>
    /// Provides the window. A headless run has none, so the app does not take it then.
    /// </summary>
    /// <remarks>
    /// The window is the gem's, which cannot unload while the app holds it.
    /// </remarks>
    public EntryPointBuilder<T> Window(Func<T, IWindow> get) =>
        TakenByCore(
            get,
            static (window, core) =>
            {
                if (core.App.IsHeadless)
                    return new Subscription(() => { });

                core.App.Window = window;

                return new Subscription(() => core.App.Window = null);
            }
        );

    /// <summary>
    /// Provides the GPU, which Core renders with.
    /// </summary>
    public EntryPointBuilder<T> GraphicsApi(Func<T, IGraphicsApi> get) =>
        TakenByCore(
            get,
            static (gpu, core) =>
            {
                core.Gpu = gpu;

                return new Subscription(() => core.Gpu = null);
            }
        );

    /// <summary>
    /// Sends each line of the log to a part.
    /// </summary>
    public EntryPointBuilder<T> LogSink(Func<T, ILogSink> get)
    {
        _gem.LogSinks.Add(made => get((T)made));

        return this;
    }

    /// <summary>
    /// Lets a part add to a save of the world and read it back.
    /// </summary>
    public EntryPointBuilder<T> HookIntoWorldSave(Func<T, IHookIntoWorldSave> get)
    {
        _gem.WorldSaveHooks.Add(made => get((T)made));

        return this;
    }

    /// <summary>
    /// Lets a part do its work while the world is replaced.
    /// </summary>
    public EntryPointBuilder<T> HookIntoDomainLoading(Func<T, IHookIntoDomainLoading> get)
    {
        _gem.DomainLoadingHooks.Add(made => get((T)made));

        return this;
    }

    /// <summary>
    /// Makes a part read the files of <typeparamref name="TAsset"/>.
    /// </summary>
    public EntryPointBuilder<T> Importer<TAsset>(Func<T, IAssetImporter<TAsset>> get)
        where TAsset : IAsset<TAsset>
    {
        _gem.Importers.Add(new AssetPart(typeof(TAsset), (made, assets) => assets.RegisterImporter(get((T)made))));

        return this;
    }

    /// <summary>
    /// Makes a part write the files of <typeparamref name="TAsset"/>.
    /// </summary>
    public EntryPointBuilder<T> Exporter<TAsset>(Func<T, IAssetExporter<TAsset>> get)
        where TAsset : IAsset<TAsset>
    {
        _gem.Exporters.Add(new AssetPart(typeof(TAsset), (made, assets) => assets.RegisterExporter(get((T)made))));

        return this;
    }

    /// <summary>
    /// Makes a part make the copies of the scripts of its language.
    /// </summary>
    public EntryPointBuilder<T> ScriptFactory(Func<T, IScriptFactory> get)
    {
        _gem.ScriptFactories.Add(made => get((T)made));

        return this;
    }

    /// <summary>
    /// Runs the step of a part that takes and makes nothing on the render thread, after the other steps.
    /// </summary>
    public EntryPointBuilder<T> Step(Func<T, IRender> get)
    {
        _gem.Steps.Add(made => RenderStep.Of(get((T)made), _gem.Name));

        return this;
    }

    /// <summary>
    /// Runs the step of a part that takes a <typeparamref name="TInput"/> on the render thread, after the steps that
    /// make what it takes.
    /// </summary>
    /// <param name="get">The part, from the made object.</param>
    /// <param name="take">
    /// How the input is built from what the steps before it made, for an input that is a record of other steps'
    /// outputs. Left out, the input is one output of another step.
    /// </param>
    public EntryPointBuilder<T> StepFrom<TInput>(
        Func<T, IRenderFrom<TInput>> get,
        Func<StepInputs, TInput>? take = null
    )
        where TInput : struct
    {
        _gem.Steps.Add(made => RenderStep.From(get((T)made), _gem.Name, take));

        return this;
    }

    /// <summary>
    /// Runs the step of a part that makes a <typeparamref name="TOutput"/> for other steps on the render thread.
    /// </summary>
    public EntryPointBuilder<T> StepInto<TOutput>(Func<T, IRenderInto<TOutput>> get)
        where TOutput : struct
    {
        _gem.Steps.Add(made => RenderStep.Into(get((T)made), _gem.Name));

        return this;
    }

    /// <summary>
    /// Runs the step of a part that takes a <typeparamref name="TInput"/> and makes a <typeparamref name="TOutput"/>
    /// on the render thread, as <see cref="StepFrom{TInput}"/> and <see cref="StepInto{TOutput}"/> in one.
    /// </summary>
    public EntryPointBuilder<T> Step<TInput, TOutput>(
        Func<T, IRender<TInput, TOutput>> get,
        Func<StepInputs, TInput>? take = null
    )
        where TInput : struct
        where TOutput : struct
    {
        _gem.Steps.Add(made => RenderStep.Of(get((T)made), _gem.Name, take));

        return this;
    }

    /// <summary>
    /// Adds the console command that <paramref name="make"/> builds from the object, or a <see cref="ConsoleQuery"/>
    /// under <c>query</c>, for the rest of the run.
    /// </summary>
    /// <remarks>
    /// Its action starts on the game thread. When it returns a task, the CLI waits for it before it runs another
    /// command. Give it a name that no other command has: the first one that Magic adds keeps the name.
    /// </remarks>
    public EntryPointBuilder<T> Command(Func<T, Command> make)
    {
        _gem.Commands.Add(made => make((T)made));

        return this;
    }

    // Provides a part that Core takes when the gem is made, and gives back when the gem ends.
    private EntryPointBuilder<T> TakenByCore<TPart>(Func<T, TPart> get, Func<TPart, CoreParts, Subscription> take)
        where TPart : class
    {
        Provides(get);
        _gem.CoreParts.Add((made, core) => take(get((T)made), core));

        return this;
    }
}
