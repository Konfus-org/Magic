using System.Collections.Immutable;
using System.CommandLine;
using System.Linq;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>set</c>: sets a setting of a gem, by its key, or a member of its value, or a value of an entity, of a whole
/// component of it or of an asset, named by a path, to a value.
/// </summary>
/// <remarks>
/// <see cref="ValueText"/> reads the value (<c>1 2 3</c> for a position), <see cref="EntityPaths"/> reads the path of
/// an entity, and <see cref="CommandLookups.FindAssetPath"/> the path of an asset. <c>export</c> writes a changed asset
/// back to its own file.
/// </remarks>
internal sealed class SetCommand(
    App app,
    Settings settings,
    Assets assets,
    World world,
    JsonDialect json,
    Threads threads,
    IShaderCompiler? compiler,
    IProgress<LoadProgress> progress
)
{
    // The assets that set changed, held so that the GC frees none of them before an export writes it: an asset stays
    // only while something holds it. One that was read again from its file lost its change, so it is let go. Game
    // thread.
    private readonly Dictionary<ulong, object> _changed = [];

    /// <summary>
    /// Lets go of each changed asset that was read again from its file, as after an export.
    /// </summary>
    /// <remarks>
    /// Game thread.
    /// </remarks>
    public void Update(in Frame frame)
    {
        foreach (AssetChanged asset in frame.Events.Get<AssetChanged>())
        {
            if (_changed.ContainsKey(asset.Id))
                DropReplacedAsync(asset.Id).FireAndForget(ProcessLog.One);
        }
    }

    /// <summary>
    /// <c>set</c>, which runs <see cref="SetAsync"/>.
    /// </summary>
    internal Command Create()
    {
        Argument<string> what = new("setting")
        {
            Description =
                "A setting's key, as Rendering.Resolution, then its members; or the path to an entity's value or to a whole component: the entity a tag or an id, each part its name or initials; or the path to a value of an asset: the asset its path or its id, then its members",
        };
        Argument<string[]> values = new("value")
        {
            Description =
                "The value in JSON, in single quotes so that it keeps its double quotes, or one per field, as 1 2 3 for a position",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => [],
        };
        Command command = new(
            "set",
            "Sets a setting, as Rendering.Resolution 2560 1440, or a member of its value; or sets an entity's value, as entity.component.member and on to any depth, then the value; or a whole component, as entity.component then its JSON in single quotes; or a value of an asset, as Samples/Materials/Carpet.mat.params.color then its JSON in single quotes"
        )
        {
            what,
            values,
        };
        command.SetAction((parsed, cancel) => SetAsync(parsed.GetRequiredValue(what), parsed.GetRequiredValue(values)));

        return command;
    }

    private async Task SetAsync(string what, string[] values)
    {
        // A setting for its key, or a member of its value: the words read as the type it is declared as.
        if (SettingPaths.Find(settings, what) is { } found)
        {
            Result set = SettingPaths.Write(json, found.Property, found.Members, values);
            if (set.Ok)
                ProcessLog.One.Info($"Set {what} to {string.Join(' ', values)}.");
            else
                ProcessLog.One.Error($"{what} was not set: {set.Error}");

            return;
        }

        // Else an entity's value, on each entity the path names that has the component.
        Result<int> written = EntityPaths.Write(world, json, what, values);
        if (written.Ok)
        {
            ProcessLog.One.Info(
                $"Set {what} to {string.Join(' ', values)} on {written.Value} {(written.Value == 1 ? "entity" : "entities")}."
            );

            return;
        }

        // Else a value of the asset that the path names before its members.
        if (CommandLookups.FindAssetPath(assets, what) is { } asset)
        {
            await SetAssetAsync(asset, values).ConfigureAwait(false);

            return;
        }

        ProcessLog.One.Error($"{what} was not set: {written.Error}");
    }

    // Loads the asset, then writes the values into it on the game thread, where an asset is changed.
    private async Task SetAssetAsync((IndexedFile Asset, string[] Members) asset, string[] values)
    {
        Result<object> loaded = await assets.LoadAsync(asset.Asset.Id, progress, app.Lifetime).ConfigureAwait(false);
        Result named = loaded.Ok
            ? await CheckParamAsync(loaded.Value, asset.Members).ConfigureAwait(false)
            : Result.Failure(loaded.Error);
        await threads.Enter(EngineThread.Game);

        string path = $"{asset.Asset.Path}.{string.Join('.', asset.Members)}";
        if (!named.Ok || !loaded.Ok)
        {
            ProcessLog.One.Error($"{path} was not set: {named.Error}");

            return;
        }

        Result written = EntityPaths.WriteMembers(json, loaded.Value, loaded.Value.GetType(), asset.Members, values);
        if (!written.Ok)
        {
            ProcessLog.One.Error($"{path} was not set: {written.Error}");

            return;
        }

        _changed[asset.Asset.Id] = loaded.Value;
        ProcessLog.One.Info($"Set {path} to {string.Join(' ', values)}.");
    }

    // Fails when members name a param that the shader of the material does not have, which nothing would read. A run
    // with no compiler, or a shader that does not compile, cannot tell, and then the param is taken as it is.
    private async Task<Result> CheckParamAsync(object asset, string[] members)
    {
        if (
            compiler is null
            || asset is not Material material
            || members is not [string first, string name]
            || EntityPaths.ReadMembers(json, material, typeof(Material), [first])
                is not { Ok: true, Value.Value: MaterialParamDictionary held }
            || held.ContainsKey(name)
        )
        {
            return Result.Success();
        }

        ShaderTypeArgument type = ShaderTypeArgument.CreateForMaterial(assets, material.Shader);
        Result<ImmutableArray<ShaderField>> fields = await compiler
            .ReflectAsync(type, app.Lifetime)
            .ConfigureAwait(false);
        if (!fields.Ok)
            return Result.Success();

        // The sampler of a texture comes with the texture, so no param sets it.
        string[] names = [.. fields.Value.Where(field => field.Struct != "SamplerRef").Select(field => field.Name)];

        return names.Contains(name)
            ? Result.Success()
            : Result.Failure($"the shader {type.Type} has no param {name}, only {string.Join(", ", names)}.");
    }

    // The load waits for the new read. It gives the held object when the file does not read, or when a set changed the
    // new one before this ran, and then the change stays held.
    private async Task DropReplacedAsync(ulong id)
    {
        Result<object> loaded = await assets.LoadAsync(id, null, app.Lifetime).ConfigureAwait(false);
        await threads.Enter(EngineThread.Game);
        if (_changed.TryGetValue(id, out object? held) && !(loaded.Ok && ReferenceEquals(loaded.Value, held)))
            _changed.Remove(id);
    }
}
