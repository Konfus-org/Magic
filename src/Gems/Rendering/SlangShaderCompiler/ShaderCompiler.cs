using System.Collections.Immutable;
using Magic.Debugging;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// Compiles Slang entries to SPIR-V and reflects their structs, and caches each result under a hash of its sources.
/// </summary>
/// <remarks>
/// Each call reads the modules (<see cref="ShaderModules"/>), then reads the result from the cache
/// (<see cref="ShaderCache"/>). Only a result that is not cached runs on a worker of the pool
/// (<see cref="SlangWorkers"/>), so an unchanged entry never compiles twice.
/// </remarks>
internal sealed class ShaderCompiler : Disposable, IShaderCompiler
{
    private readonly Assets _assets;

    private readonly AssetCache _assetCache;

    private readonly SlangShaderCompilerSettings _settings;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private readonly ShaderModules _modules;

    private readonly ShaderCache _cache = new();

    private readonly SlangWorkers _workers;

    internal ShaderCompiler(
        App app,
        Assets assets,
        AssetCache assetCache,
        Metrics metrics,
        SlangShaderCompilerSettings settings,
        int workerCount,
        TimeProvider time,
        Log log
    )
    {
        _assets = assets;
        _assetCache = assetCache;
        _settings = settings;
        _time = time;
        _log = log;
        _modules = new ShaderModules(assets);
        _workers = new SlangWorkers(workerCount, metrics, time, app.Lifetime);
        Track(_workers);
    }

    public async Task<Result<CompiledShader>> CompileAsync(ShaderEntry entry, CancellationToken cancel)
    {
        if (_assets.GetPath(entry.Module) is not { } entryPath)
            return Result.Failure($"the shader {entry.Module.Id} is not an asset.");

        // The entry's module, then the module of each type argument.
        List<string> roots = [entryPath];
        List<(string Path, string Type)> typeArguments = [];
        foreach (ShaderTypeArgument argument in entry.TypeArguments)
        {
            if (_assets.GetPath(argument.Module) is not { } path)
                return Result.Failure($"the shader {argument.Module.Id} is not an asset.");

            roots.Add(path);
            typeArguments.Add((path, argument.Type));
        }

        Result<ImmutableArray<SlangModule>> modules = await _modules.LoadAsync(roots, cancel).ConfigureAwait(false);
        if (!modules.Ok)
            return Result.Failure(modules.Error);

        // Read once, so the compile is made and cached at the same level.
        ShaderOptimization optimization = _settings.ShaderOptimization;
        ulong key = ShaderCache.GetKey(entryPath, entry, typeArguments, optimization);
        ulong version = ShaderCache.GetVersion(modules.Value);
        Result<CompiledShader> cached = await _assetCache
            .ReadAsync<CompiledShader>(key, version, _cache, cancel)
            .ConfigureAwait(false);
        if (cached.Ok)
        {
            _log.Verbose($"Shader read from the cache: {entryPath}: {entry.Name}.");

            return cached;
        }

        _log.Verbose($"Shader compiling: {entryPath}: {entry.Name}.");
        long started = _time.GetTimestamp();
        Result<CompiledShader> compiled = await _workers
            .RunAsync(
                worker => SlangProgram.Compile(worker, modules.Value, entryPath, entry, typeArguments, optimization),
                "compile",
                cancel
            )
            .ConfigureAwait(false);
        if (!compiled.Ok)
            return Result.Failure($"{entryPath}: {entry.Name} did not compile: {compiled.Error}");

        _log.Verbose(
            $"Shader compiled: {entryPath}: {entry.Name}, in {_time.GetElapsedTime(started).TotalMilliseconds:F0} ms."
        );
        await _assetCache.WriteAsync(key, version, compiled.Value, _cache, cancel).ConfigureAwait(false);

        return compiled;
    }

    /// <summary>
    /// Reflects the fields of the struct that <paramref name="type"/> names, as a buffer lays them out; or why not.
    /// </summary>
    public async Task<Result<ImmutableArray<ShaderField>>> ReflectAsync(
        ShaderTypeArgument type,
        CancellationToken cancel
    )
    {
        Result<Reflection> reflected = await ReflectAsync(type, string.Empty, Reflection.ReadFields, cancel)
            .ConfigureAwait(false);

        return reflected.Ok ? Result.Success(reflected.Value.Fields) : Result.Failure(reflected.Error);
    }

    /// <summary>
    /// Reflects the integer constant that the struct <paramref name="type"/> names declares under
    /// <paramref name="name"/>; or why not.
    /// </summary>
    public async Task<Result<long>> ReflectConstantAsync(ShaderTypeArgument type, string name, CancellationToken cancel)
    {
        Result<Reflection> reflected = await ReflectAsync(
                type,
                name,
                (layout, found) => Reflection.ReadConstant(layout, found, name),
                cancel
            )
            .ConfigureAwait(false);
        if (!reflected.Ok)
            return Result.Failure(reflected.Error);

        return reflected.Value.Constant is { } value
            ? Result.Success(value)
            : Result.Failure($"{type.Type} declares no integer constant {name}.");
    }

    /// <summary>
    /// Reflects whether the struct that <paramref name="type"/> names implements the interface
    /// <paramref name="contract"/>; or why that is not known.
    /// </summary>
    public async Task<Result<bool>> ReflectConformsAsync(
        ShaderTypeArgument type,
        string contract,
        CancellationToken cancel
    )
    {
        // Cached as a constant of 1 or 0, under a name that no constant has.
        Result<Reflection> reflected = await ReflectAsync(
                type,
                $"implements {contract}",
                (layout, found) => Reflection.ReadConforms(layout, found, contract),
                cancel
            )
            .ConfigureAwait(false);

        return reflected.Ok ? Result.Success(reflected.Value.Constant == 1) : Result.Failure(reflected.Error);
    }

    // Reads with read the struct that type names, in a session of its module and
    // its imports; or why not.
    // The result is cached under the struct and the constant asked of it, which is empty for the
    // fields.
    private async Task<Result<Reflection>> ReflectAsync(
        ShaderTypeArgument type,
        string constant,
        Func<nint, nint, Reflection> read,
        CancellationToken cancel
    )
    {
        if (_assets.GetPath(type.Module) is not { } path)
            return Result.Failure($"the shader {type.Module.Id} is not an asset.");

        Result<ImmutableArray<SlangModule>> modules = await _modules.LoadAsync([path], cancel).ConfigureAwait(false);
        if (!modules.Ok)
            return Result.Failure(modules.Error);

        ulong key = ShaderCache.GetReflectionKey(path, type.Type, constant);
        ulong version = ShaderCache.GetVersion(modules.Value);
        Result<Reflection> cached = await _assetCache
            .ReadAsync<Reflection>(key, version, _cache, cancel)
            .ConfigureAwait(false);
        if (cached.Ok)
            return cached;

        // A struct's layout is the same at each level, so the reflection loads the modules into the session of the
        // level that the compiles use, which a worker keeps.
        ShaderOptimization optimization = _settings.ShaderOptimization;
        Result<Reflection> reflected = await _workers
            .RunAsync(
                worker => Reflection.Read(worker, optimization, modules.Value, path, type.Type, read),
                "reflect",
                cancel
            )
            .ConfigureAwait(false);
        if (reflected.Ok)
            await _assetCache.WriteAsync(key, version, reflected.Value, _cache, cancel).ConfigureAwait(false);

        return reflected;
    }
}
